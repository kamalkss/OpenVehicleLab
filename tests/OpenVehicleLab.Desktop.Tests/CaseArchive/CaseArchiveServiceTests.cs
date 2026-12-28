using System.IO;
using System.IO.Compression;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.CaseArchive;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.CaseArchive;

/// <summary>Exporting the open recording as a case, and checking a case, without a window.</summary>
[TestFixture]
public sealed class CaseArchiveServiceTests
{
    private const string RealShapedVin = "1HGCM82633A004352";
    private static readonly string[] Removed = ["report.html"];
    private static readonly string[] Added = ["extra.txt"];

    private string _folder = string.Empty;

    private string CasePath => Path.Combine(_folder, "case.ovlcase.zip");

    [SetUp]
    public void CreateFolder()
    {
        _folder = Path.Combine(Path.GetTempPath(), "ovl-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public void DeleteFolder()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task AnExportedCaseIsValidAndItsSumIsTheOneReturned()
    {
        LoadedDiagnosticSession session = await DesktopSessionService.CreateAndOpenSyntheticDemoAsync(_folder, null, null);

        CaseArchiveExportResult result = await new CaseArchiveExportService().ExportAsync(session, CasePath);
        var check = CaseArchiveVerificationModel.Load(result.Path);

        Assert.Multiple(() =>
        {
            Assert.That(check.IsValid, Is.True);
            Assert.That(check.StatusHeadline, Does.StartWith("Valid"));
            Assert.That(check.ManifestSha256, Is.EqualTo(result.ManifestSha256));
            Assert.That(check.Problem, Is.Null);
        });
        using ZipArchive zip = ZipFile.OpenRead(CasePath);
        Assert.That(zip.Entries.Select(static e => Path.GetExtension(e.FullName)), Has.None.AnyOf(".db", ".sqlite"));
    }

    [Test]
    public async Task ChangedFilesAreNamed()
    {
        LoadedDiagnosticSession session = await DesktopSessionService.CreateAndOpenSyntheticDemoAsync(_folder, null, null);
        await new CaseArchiveExportService().ExportAsync(session, CasePath);
        using (ZipArchive zip = ZipFile.Open(CasePath, ZipArchiveMode.Update))
        {
            zip.GetEntry("report.html")!.Delete();
            using var added = new StreamWriter(zip.CreateEntry("extra.txt").Open());
            added.Write("added");
        }

        var check = CaseArchiveVerificationModel.Load(CasePath);

        Assert.Multiple(() =>
        {
            Assert.That(check.IsValid, Is.False);
            Assert.That(check.StatusHeadline, Does.StartWith("NOT valid"));
            Assert.That(check.MissingFiles, Is.EqualTo(Removed));
            Assert.That(check.UnexpectedFiles, Is.EqualTo(Added));
            Assert.That(check.TamperedFiles, Is.Empty);
        });
    }

    [Test]
    public async Task ARecordingNamedLikeAVehicleNumberIsRefusedAndNothingIsWritten()
    {
        await using (var source = new SyntheticObdDiagnosticSource())
        {
            await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(_folder), sessionId: RealShapedVin);
        }

        LoadedDiagnosticSession session = await DesktopSessionService.OpenSessionReadOnlyAsync(_folder, RealShapedVin, null, null);

        Assert.That(async () => await new CaseArchiveExportService().ExportAsync(session, CasePath),
            Throws.InstanceOf<InvalidOperationException>().With.Message.Contains("not safe to share"));
        Assert.That(File.Exists(CasePath), Is.False);
    }
}
