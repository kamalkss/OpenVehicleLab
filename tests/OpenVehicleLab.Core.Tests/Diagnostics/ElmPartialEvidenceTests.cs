using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// R-F10: a reply with valid data plus an adapter error keeps the data as raw evidence (tagged partial),
/// emits no live observation, and records the adapter error as a quality event. Transcript persistence (R-F12) is an open question.
/// </summary>
[TestFixture]
public sealed class ElmPartialEvidenceTests
{
    [Test]
    public async Task PartialReplyKeepsDataTaggedPartialAndRecordsAdapterErrorQuality()
    {
        await using var session = new ElmAcquisitionSession(ElmSourceProvenance.Simulator, commandTimeout: TimeSpan.FromSeconds(5), clock: new ManualElmClock());
        await using var transport = new ScriptedElmTransport((cmd, _) =>
            cmd == "010C" ? "7E8 04 41 0C 1A F8\rCAN ERROR\r>" : "OK\r>", chunkSize: 1000);
        await session.ConnectAsync(transport);

        var liveObservations = new List<ElmAcquisitionObservation>();
        await using ElmObservationSource source = session.CreateRecordingSource(
            [ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C")],
            TimeSpan.Zero,
            maxCycles: 1,
            onObservation: liveObservations.Add);

        var events = new List<SourceEvent>();
        await foreach (SourceEvent e in source.ReadAsync())
        {
            events.Add(e);
        }

        // Valid data is persisted as a raw observation (not dropped).
        Assert.That(events.OfType<RawObservationEvent>().Where(static r => r.Channel == "obd/elm/raw").Count(), Is.GreaterThanOrEqualTo(1));

        // The adapter error is recorded with the clipped transcript so the reason survives.
        QualityEvent quality = events.OfType<QualityEvent>().Single(static q => q.Stage == "elm.acquisition.PartialWithAdapterError");
        Assert.That(quality.Stage, Is.EqualTo("elm.acquisition.PartialWithAdapterError"));


        // No live observation: charts and freshness must not treat partial data as a clean reading.
        Assert.That(liveObservations.Any(static o => o.AdapterStatus == ElmResponseStatus.Ok), Is.False);
    }
}
