using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>The voltage the adapter measures itself, saved with the recording. A scripted adapter; nothing is opened.</summary>
[TestFixture]
public sealed class AdapterVoltageRecordingTests
{
    [Test]
    public async Task TheAdapterVoltageIsSavedReplayedAndSetAgainstTheModule()
    {
        (DiagnosticInvestigationReport report, DiagnosticInvestigationReport again) = await RecordAsync("12.1V");

        DerivedSignalSample[] drops = [.. report.DerivedSignals!.Samples.Where(s => s.SignalId == DerivedSignalCatalog.SupplyVoltageDrop && s.IsAssessed)];
        CheckUpSection battery = CheckUpBuilder.Build(report, "a test", "complete").Sections.Single(s => s.Topic == CheckUpTopic.Battery);
        string shown = string.Join(" | ", battery.Items.SelectMany(i => i.Rows.Select(r => $"{r.Name}: {r.Value}").Prepend(i.Text)).Prepend(battery.Summary));

        Assert.Multiple(() =>
        {
            Assert.That(report.AdapterVoltages, Is.Not.Empty);
            Assert.That(report.AdapterVoltages.Select(v => v.Volts.ToString()).Distinct(), Is.EqualTo(Twelve));
            Assert.That(report.AdapterVoltages.Select(v => v.EvidenceReference.SourceEcu), Is.All.Null);
            Assert.That(report.InvalidAdapterVoltageCount, Is.Zero);
            Assert.That(report.ObservedRawResponses, Has.None.Matches<DiagnosticResponseEnvelope>(r => r.ServiceId == 0));
            Assert.That(drops, Is.Not.Empty);
            Assert.That(drops.Select(s => s.Value!.Value), Is.All.EqualTo(0.1m));
            Assert.That(shown, Does.Contain("At the adapter: 12.1 V"));
            Assert.That(shown, Does.Contain("Adapter minus this module: 0.1 V"));
            Assert.That(shown, Does.Not.Contain("not saved"));
            Assert.That(again.EvidenceDigest, Is.EqualTo(report.EvidenceDigest));
            Assert.That(again.AdapterVoltages.Select(v => v.TimestampTicks), Is.EqualTo(report.AdapterVoltages.Select(v => v.TimestampTicks)));
        });
    }

    [TestCase("?")]
    [TestCase("0.0V")]
    [TestCase("99.9V")]
    [TestCase("junk")]
    [TestCase("-12.0V")]
    public async Task AReplyThatIsNoVoltageIsKeptButNeverUsed(string reply)
    {
        (DiagnosticInvestigationReport report, _) = await RecordAsync(reply);

        Assert.Multiple(() =>
        {
            Assert.That(report.AdapterVoltages, Is.Empty);
            Assert.That(report.InvalidAdapterVoltageCount, Is.GreaterThan(0));
            Assert.That(report.DerivedSignals!.Samples.Where(s => s.SignalId == DerivedSignalCatalog.SupplyVoltageDrop && s.IsAssessed), Is.Empty);
            Assert.That(report.IsPartialAnalysis, Is.False);
        });
    }

    private static readonly string[] Twelve = ["121e-1"];

    private static async Task<(DiagnosticInvestigationReport, DiagnosticInvestigationReport)> RecordAsync(string voltage)
    {
        using var workspace = new TempWorkspace("ovl-adapter-voltage");
        var store = new SqliteSessionStore(workspace.RootPath);
        CarProfile car = CarProfile.All.Single(c => c.Id == "lexus-is250-2011");
        var profile = ElmConnectionProfile.CreateBluetoothAdapter(car) with
        {
            AdapterVoltageInterval = TimeSpan.Zero,
            UseMultiPidRequests = false,
        };
        await using var session = new ElmAcquisitionSession(profile);
        await using var transport = new ScriptedElmTransport(
            (cmd, _) => cmd switch
            {
                "ATRV" => voltage + "\r>",
                "ATDPN" => "6\r>",
                "0100" => "7E8 06 41 00 00 10 00 01\r>",
                "0120" => "7E8 06 41 20 00 00 00 01\r>",
                "0140" => "7E8 06 41 40 40 00 00 00\r>",
                "010C" => "7E8 04 41 0C 00 00\r>",
                "0142" => "7E8 04 41 42 2E E0\r>",
                _ => cmd.StartsWith("AT", StringComparison.Ordinal) ? "OK\r>" : "NO DATA\r>",
            },
            chunkSize: 1000);
        await session.ConnectAsync(transport);
        await using (ElmObservationSource source = session.CreateRecordingSource(
            [.. ElmOperationPolicy.PolledMeasurementOperations.Where(static o => o.WireCommand is "010C" or "0142")],
            TimeSpan.Zero, maxCycles: 3, onObservation: null))
        {
            await RecordingCoordinator.RecordAsync(source, store, RecordingOptions.Default, "voltage-01");
        }

        async Task<DiagnosticInvestigationReport> ReplayAsync()
        {
            await using var reader = await store.OpenTerminalSnapshotAsync("voltage-01");
            return await DiagnosticSessionReplay.InvestigateSessionAsync(reader);
        }

        return (await ReplayAsync(), await ReplayAsync());
    }
}
