using System.IO.Compression;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>ovl case export and ovl case verify.</summary>
[TestFixture]
public sealed class CaseCliTests : Wave8CliTestBase
{
    private static readonly string[] Expected = ["manifest.json", "report.html", "summary.txt", "readings.csv", "bookmarks.json"];

    private string CasePath => Path.Combine(Folder, "case.ovlcase.zip");

    private string Export()
    {
        (int exit, string output, string error) = Run("case", "export", "--workspace", Workspace, "--session", SessionId, "--out", CasePath);
        Assert.That(exit, Is.Zero, error);
        return Regex.Match(output, "Manifest SHA-256: ([0-9a-f]{64})").Groups[1].Value;
    }

    [Test]
    public void AnExportedCaseVerifiesWithItsManifestSum()
    {
        string sum = Export();

        (int exit, string output, _) = Run("case", "verify", CasePath, "--expected-manifest-sha256", sum.ToUpperInvariant());

        Assert.That(sum, Has.Length.EqualTo(64));
        Assert.That(exit, Is.Zero, output);
        Assert.That(output, Does.Contain("Valid").And.Contain(sum));
        using ZipArchive zip = ZipFile.OpenRead(CasePath);
        Assert.That(zip.Entries.Select(static e => e.FullName),
            Is.EquivalentTo(Expected));
    }

    [Test]
    [Category("Slow")]
    public void AChangedAnAddedAndARemovedFileAreNamed()
    {
        Export();
        using (ZipArchive zip = ZipFile.Open(CasePath, ZipArchiveMode.Update))
        {
            using (var writer = new StreamWriter(zip.GetEntry("summary.txt")!.Open()))
            {
                writer.Write('X');
            }

            zip.GetEntry("bookmarks.json")!.Delete();
            using var added = new StreamWriter(zip.CreateEntry("extra.txt").Open());
            added.Write("added");
        }

        (int exit, string output, _) = Run("case", "verify", CasePath);

        Assert.That(exit, Is.Not.Zero);
        Assert.That(output, Does.Contain("Changed: summary.txt").And.Contain("Missing: bookmarks.json").And.Contain("Unexpected: extra.txt"));
    }

    [Test]
    public void AnotherExpectedSumFails()
    {
        Export();

        (int exit, string output, _) = Run("case", "verify", CasePath, "--expected-manifest-sha256", new string('0', 64));

        Assert.That(exit, Is.Not.Zero);
        Assert.That(output, Does.Contain("does not match"));
    }

    [Test]
    public async Task ARecordingNamedLikeAVehicleNumberIsRefusedAndNothingIsWritten()
    {
        const string Planted = "1HGCM82633A004352";
        await RecordAsync(Planted);

        (int exit, _, string error) = Run("case", "export", "--workspace", Workspace, "--session", Planted, "--out", CasePath);

        Assert.That(exit, Is.Not.Zero);
        Assert.That(error, Does.Contain("not safe to share").And.Not.Contain(Planted));
        Assert.That(Directory.GetFiles(Folder), Is.Empty);
    }

    [Test]
    public void AnExistingFileIsNeverReplaced()
    {
        File.WriteAllText(CasePath, "mine");

        (int exit, _, _) = Run("case", "export", "--workspace", Workspace, "--session", SessionId, "--out", CasePath);

        Assert.That(exit, Is.Not.Zero);
        Assert.That(File.ReadAllText(CasePath), Is.EqualTo("mine"));
    }

    [TestCase("case")]
    [TestCase("case", "verify")]
    [TestCase("case", "export", "--workspace", "w")]
    [TestCase("case", "verify", "a.zip", "--expected-manifest-sha256", "zz")]
    public void MissingOrWrongArgumentsAreAUsageError(params string[] args) => Assert.That(Run(args).Exit, Is.EqualTo(2));
}
