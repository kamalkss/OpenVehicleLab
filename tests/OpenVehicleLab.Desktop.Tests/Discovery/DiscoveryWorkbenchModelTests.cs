using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Import;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Discovery;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.Storage.Tests;

namespace OpenVehicleLab.Desktop.Tests.Discovery;

/// <summary>Signal discovery and signalset import for the open recording. Everything here is invented.</summary>
[TestFixture]
public sealed class DiscoveryWorkbenchModelTests
{
    private const string Signalset = """
        {"commands":[
          {"hdr":"7E0","cmd":{"22":"1001"},"signals":[{"id":"RIGHT","fmt":{"bix":0,"len":16,"div":4,"unit":"rpm"}}]},
          {"hdr":"7E0","cmd":{"22":"F190"},"signals":[{"id":"NUMBER","fmt":{"bix":0,"len":16,"unit":"rpm"}}]}
        ]}
        """;

    private string _folder = string.Empty;
    private LoadedDiagnosticSession _session = null!;

    [SetUp]
    public async Task RecordAsync()
    {
        _folder = Path.Combine(Path.GetTempPath(), "ovl-discovery-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        await using (var source = new Wave8RecordingSource())
        {
            await RecordingCoordinator.RecordAsync(source, new SqliteSessionStore(_folder), sessionId: "discovery");
        }

        _session = await DesktopSessionService.OpenSessionReadOnlyAsync(_folder, "discovery", null, null);
    }

    [TearDown]
    public void DeleteFolder()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private string WriteSignalset()
    {
        string path = Path.Combine(_folder, "signalset.json");
        File.WriteAllText(path, Signalset);
        return path;
    }

    private static ObdbImportOptions Car => new("Synthetic", "Car", 2011);

    [Test]
    public async Task CandidatesAreListedAsUnverified()
    {
        var model = new DiscoveryWorkbenchModel();

        await model.FindCandidatesAsync(_session);

        Assert.That(model.IsBusy, Is.False);
        Assert.That(model.Candidates.Select(static c => c.Status), Is.All.EqualTo("candidate_unverified"));
        Assert.That(model.Candidates.Select(static c => c.CanId), Has.Member("0x123").And.Member("7E8"));
        Assert.That(DiscoveryWorkbenchModel.Banner, Does.Contain("Unverified"));
    }

    [Test]
    public async Task ImportShowsImportedAndSkippedRows()
    {
        var model = new DiscoveryWorkbenchModel();

        await model.ImportAsync(WriteSignalset(), Car);

        Assert.That(model.ImportRows.Select(static r => (r.SignalId, r.Status)),
            Is.EquivalentTo(new[] { ("obdb.RIGHT", "imported"), (string.Empty, "skipped") }));
        Assert.That(model.ImportRows.Single(static r => r.Status == "imported").Level, Is.EqualTo(0));
        Assert.That(model.ImportRows.Single(static r => r.Status == "skipped").Reason, Does.Contain("vehicle number"));
        Assert.That(model.CanSave, Is.True);
    }

    [Test]
    public async Task APassedCheckPromotesTheSignalAndTheSavedFileLoads()
    {
        var model = new DiscoveryWorkbenchModel();
        await model.ImportAsync(WriteSignalset(), Car);

        await model.CheckAsync(_session, "obdb.RIGHT", "obd.engine_speed", Wave8RecordingSource.Calibration);
        string checkedStatus = model.StatusText;
        string saved = Path.Combine(_folder, "pack.v2.json");
        model.Save(saved);

        Assert.That(checkedStatus, Does.StartWith("Passed"));
        Assert.That(model.ImportRows.Single(static r => r.SignalId == "obdb.RIGHT").Level, Is.EqualTo(2));
        Assert.That(VehicleDefinitionLoader.LoadFromFile(saved).Pack!.CalibrationRestriction, Is.EqualTo(Wave8RecordingSource.Calibration));
    }

    [Test]
    public async Task AFailedCheckLeavesTheSignalAtLevelZero()
    {
        var model = new DiscoveryWorkbenchModel();
        await model.ImportAsync(WriteSignalset(), Car);

        await model.CheckAsync(_session, "obdb.RIGHT", "obd.vehicle_speed", Wave8RecordingSource.Calibration);

        Assert.That(model.StatusText, Does.StartWith("NOT passed"));
        Assert.That(model.ImportRows.Single(static r => r.SignalId == "obdb.RIGHT").Level, Is.EqualTo(0));
    }

    [Test]
    public async Task ARefusedFileSaysWhyAndCannotBeSaved()
    {
        var model = new DiscoveryWorkbenchModel();

        await model.ImportAsync(Path.Combine(_folder, "missing.json"), Car);

        Assert.That(model.CanSave, Is.False);
        Assert.That(model.StatusText, Does.Contain("could not be read").And.Not.Contain(_folder));
    }

    [Test]
    public async Task ClearingForgetsCandidatesOfAnotherRecording()
    {
        var model = new DiscoveryWorkbenchModel();
        await model.FindCandidatesAsync(_session);

        model.Clear();

        Assert.That(model.Candidates, Is.Empty);
    }
}
