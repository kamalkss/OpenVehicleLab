using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>CAR-30 over a saved session. All data is invented.</summary>
[TestFixture]
public sealed class DerivedSignalReplayTests
{
    private const string SessionId = "derived-replay";

    [Test]
    public async Task TheSameSessionAlwaysGivesTheSameValuesAndKeepsItsDigest()
    {
        using var workspace = new TempWorkspace("ovl-derived");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (var source = new SyntheticObdTimeSeriesSource())
        {
            await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, SessionId);
        }

        string digest = await DigestAsync(store);
        DiagnosticInvestigationReport first = await InvestigateAsync(store);
        DiagnosticInvestigationReport second = await InvestigateAsync(store);

        Assert.That(JsonSerializer.SerializeToUtf8Bytes(second.DerivedSignals), Is.EqualTo(JsonSerializer.SerializeToUtf8Bytes(first.DerivedSignals)));
        Assert.That((first.EvidenceDigest, second.EvidenceDigest, await DigestAsync(store)), Is.EqualTo((digest, digest, digest)));

        // Clock segment 2: bank 1 is 10.15625 + 19.53125, bank 2 is 0 + 0.78125.
        DerivedSignalSample[] values = [.. first.DerivedSignals!.Samples.Where(s => s.IsAssessed)];
        Assert.That(
            string.Join(" ", values.Select(s => FormattableString.Invariant($"{s.SignalId}@{s.ClockSegmentId}={s.Value:0.#####}"))),
            Is.EqualTo("calc.total_fuel_trim_bank1@2=29.6875 calc.total_fuel_trim_bank2@2=0.78125 calc.fuel_trim_bank_delta@2=28.90625"));
        Assert.That(values.SelectMany(s => s.InputEvidenceReferences).All(r => r.IsPersisted && r.SessionId == SessionId), Is.True);

        // The 4 seconds of warm-up in clock segment 1 must not become a rate, alone or joined with segment 2.
        Assert.That(first.DerivedSignals.Samples.Where(s => s.SignalId == DerivedSignalCatalog.CoolantWarmupRate).Select(s => s.Value), Is.All.Null);
    }

    private static async Task<string> DigestAsync(SqliteSessionStore store)
    {
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId);
        return (await ReplayEngine.ReplayAsync(reader)).EvidenceDigest;
    }

    private static async Task<DiagnosticInvestigationReport> InvestigateAsync(SqliteSessionStore store)
    {
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(SessionId);
        return await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
    }
}
