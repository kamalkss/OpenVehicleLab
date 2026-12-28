using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>CAR-60 over saved sessions. All data is invented; "physical" is only a label here.</summary>
[TestFixture]
public sealed class BaselineReplayTests
{
    [Test]
    public async Task FourSavedRecordingsAreComparedWithoutChangingTheirDigests()
    {
        using var workspace = new TempWorkspace("ovl-baseline");
        var store = new SqliteSessionStore(workspace.RootPath);
        string[] ids = ["h1", "h2", "h3", "today"];
        foreach (string id in ids)
        {
            await using var source = new ScriptedObdSource(EvidenceOrigin.Physical, Drive(id == "today" ? (byte)0x99 : (byte)0x80, (byte)(130 + Array.IndexOf(ids, id))));
            await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, id);
        }

        BaselineSessionSnapshot[] sessions = await Task.WhenAll(ids.Select((id, day) => SnapshotAsync(store, id, day + 1)));
        BaselineComparisonResult first = BaselineComparator.Compare(sessions[3], [.. sessions]);
        BaselineComparisonResult second = BaselineComparator.Compare(sessions[3], [.. sessions]);

        Assert.That(first.Status, Is.EqualTo(BaselineStatus.Ready));
        SignalDriftResult trim = first.Comparisons.Single(c => c.SignalId == "obd.long_term_fuel_trim_bank1");
        Assert.That((trim.Assessment, trim.SignedDeltaFromMedian, trim.Target.SampleCount), Is.EqualTo((DriftAssessment.OutsideBaselineBand, 19.53125m, 500)));
        Assert.That(trim.EvidenceReferences.All(r => r.IsPersisted && r.SessionId == "today"), Is.True);
        Assert.That(JsonSerializer.Serialize(second), Is.EqualTo(JsonSerializer.Serialize(first)));

        foreach (BaselineSessionSnapshot session in sessions)
        {
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(session.SessionId);
            Assert.That((await ReplayEngine.ReplayAsync(reader)).EvidenceDigest, Is.EqualTo(session.Report.EvidenceDigest));
        }
    }

    [Test]
    [Category("Slow")]
    public async Task SavedWidebandReadingsAreComparedTheSameWayTwice()
    {
        using var workspace = new TempWorkspace("ovl-baseline-wide");
        var store = new SqliteSessionStore(workspace.RootPath);
        string[] ids = ["h1", "h2", "h3", "today"];
        foreach (string id in ids)
        {
            byte high = (byte)(id == "today" ? 0x90 : 0x80);
            await using var source = new ScriptedObdSource(EvidenceOrigin.Physical,
            [
                .. Drive(0x80, (byte)(130 + Array.IndexOf(ids, id))).Take(400),
                .. Enumerable.Range(0, 10).Select(i => (40d + i / 10d, new byte[] { 0x41, 0x24, high, 0x00, 0x60, 0x00 })),
                .. Enumerable.Range(0, 10).Select(i => (41d + i / 10d, new byte[] { 0x41, 0x0C, 0x0C, 0x80 })),
                .. Enumerable.Range(0, 10).Select(i => (41d + i / 10d, new byte[] { 0x41, 0x05, 130 })),
                .. Enumerable.Range(0, 10).Select(i => (41d + i / 10d, new byte[] { 0x41, 0x0D, 0 })),
            ]);
            await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, id);
        }

        BaselineSessionSnapshot[] sessions = await Task.WhenAll(ids.Select((id, day) => SnapshotAsync(store, id, day + 1)));
        BaselineComparisonResult first = BaselineComparator.Compare(sessions[3], [.. sessions]);
        BaselineSessionSnapshot[] again = await Task.WhenAll(ids.Select((id, day) => SnapshotAsync(store, id, day + 1)));

        SignalDriftResult lambda = first.Comparisons.Single(c => c.SignalId == "ovl.obd.o2_afr");
        Assert.That(lambda.Assessment, Is.EqualTo(DriftAssessment.OutsideBaselineBand));
        Assert.That(JsonSerializer.Serialize(BaselineComparator.Compare(again[3], [.. again])), Is.EqualTo(JsonSerializer.Serialize(first)));
        foreach (BaselineSessionSnapshot session in sessions)
        {
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(session.SessionId);
            Assert.That((await ReplayEngine.ReplayAsync(reader)).EvidenceDigest, Is.EqualTo(session.Report.EvidenceDigest));
        }
    }

    /// <summary>2,000 replies, ten a second: warm idle, standing still. Equal recordings would count as copies, so the coolant differs.</summary>
    private static (double, byte[])[] Drive(byte trim, byte coolant) => [.. Enumerable.Range(0, 2_000).Select(i => (i / 10d, (i % 4) switch
    {
        0 => new byte[] { 0x41, 0x0C, 0x0C, 0x80 },
        1 => [0x41, 0x05, coolant],
        2 => [0x41, 0x0D, 0],
        _ => [0x41, 0x07, i % 8 == 3 ? trim : (byte)(trim + (i % 3) - 1)],
    }))];

    private static async Task<BaselineSessionSnapshot> SnapshotAsync(SqliteSessionStore store, string id, int day)
    {
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(id);
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay.InvestigateSessionAsync(reader, null, null, null, sampleWindow: null);
        return new(id, new DateTimeOffset(2026, 6, day, 0, 0, 0, TimeSpan.Zero), EvidenceOrigin.Physical, "car", IsUserDesignatedHealthy: true, "esp32", [], report);
    }
}
