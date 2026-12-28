using System.Diagnostics;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Acquisition;

namespace OpenVehicleLab.Desktop.Tests.Acquisition;

[TestFixture]
public sealed class SensorFreshnessPerformanceTests
{
    private const int BurstObservationCount = 20_000;
    private const int SimulatedWindowMillis = 200; // 100,000 obs/s synthetic arrival over 200 ms

    [Test]
    [Category("Slow")]
    public void SyntheticBurstMeasuresCoalescedVsUncoalescedThroughputFlushesAndManagedAllocations()
    {
        ElmApprovedOperation[] ops =
        [
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010C"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0105"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "010D"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0106"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0110"),
            ElmOperationPolicy.PolledMeasurementOperations.First(static o => o.WireCommand == "0142"),
        ];

        MeasurementChannelKey[] keys = ops
            .Select(static op => MeasurementChannelKey.FromOperation(op, "7E8", "perf-burst"))
            .ToArray();

        ElmAcquisitionObservation[] prebuiltObservations = Enumerable.Range(0, BurstObservationCount)
            .Select(i =>
            {
                ElmApprovedOperation op = ops[i % ops.Length];
                return CreateObservation(op, "7E8", 800 + (i % 4000), i * 10L);
            })
            .ToArray();

        // Warmup JIT before measuring allocations and throughput
        Warmup(keys, prebuiltObservations);

        // 1. Uncoalesced baseline: every single observation triggers tracker update + chart projection build
        var uncoalescedTracker = new ChannelFreshnessTracker("perf-burst");
        long uncoalescedUiActions = 0;
        long allocBeforeUncoalesced = GC.GetAllocatedBytesForCurrentThread();
        var swUncoalesced = Stopwatch.StartNew();
        for (int i = 0; i < BurstObservationCount; i++)
        {
            MeasurementChannelKey key = keys[i % keys.Length];
            uncoalescedTracker.RecordObservation(key, prebuiltObservations[i]);
            _ = LiveChannelChartBuilder.Build(uncoalescedTracker, key);
            uncoalescedUiActions++;
        }

        swUncoalesced.Stop();
        long uncoalescedAllocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeUncoalesced;

        // 2. Coalesced pipeline: 50ms UI flush interval over a 200ms simulated burst window (10 us per sample)
        const long fakeFreq = 1_000_000L;
        long fakeTicks = 0L;
        var coalescedTracker = new ChannelFreshnessTracker(
            "perf-burst",
            monotonicTickProvider: () => fakeTicks,
            monotonicTickFrequencyHz: fakeFreq);

        long coalescedChartBuilds = 0;
        var coalescer = new BoundedUiUpdateCoalescer(
            TimeSpan.FromMilliseconds(50),
            batch =>
            {
                foreach (KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation> item in batch)
                {
                    coalescedTracker.RecordObservation(item.Key, item.Value);
                }

                _ = LiveChannelChartBuilder.Build(coalescedTracker, keys[0]);
                coalescedChartBuilds++;
            },
            monotonicTickProvider: () => fakeTicks,
            monotonicTickFrequencyHz: fakeFreq);

        long tickStep = (SimulatedWindowMillis * 1_000L) / BurstObservationCount; // 10 us
        long allocBeforeCoalesced = GC.GetAllocatedBytesForCurrentThread();
        var swCoalesced = Stopwatch.StartNew();
        for (int i = 0; i < BurstObservationCount; i++)
        {
            fakeTicks += tickStep;
            coalescer.Enqueue(keys[i % keys.Length], prebuiltObservations[i]);
            coalescer.TryFlushDue();
        }

        coalescer.FlushPending();
        swCoalesced.Stop();
        long coalescedAllocBytes = GC.GetAllocatedBytesForCurrentThread() - allocBeforeCoalesced;

        double uncoalescedOpsPerSec = BurstObservationCount / Math.Max(1e-6, swUncoalesced.Elapsed.TotalSeconds);
        double coalescedOpsPerSec = BurstObservationCount / Math.Max(1e-6, swCoalesced.Elapsed.TotalSeconds);

        TestContext.Out.WriteLine(
            $"OVL-D2 Performance Benchmark ({BurstObservationCount} synthetic observations, {keys.Length} channels, {SimulatedWindowMillis}ms simulated burst):");
        TestContext.Out.WriteLine(
            $"  Uncoalesced : elapsed={swUncoalesced.Elapsed.TotalMilliseconds:F2} ms, throughput={uncoalescedOpsPerSec:F0} updates/s, flushes={uncoalescedUiActions}, allocated={uncoalescedAllocBytes:N0} B ({uncoalescedAllocBytes / (double)BurstObservationCount:F1} B/obs)");
        TestContext.Out.WriteLine(
            $"  Coalesced   : elapsed={swCoalesced.Elapsed.TotalMilliseconds:F2} ms, throughput={coalescedOpsPerSec:F0} updates/s, flushes={coalescer.UiFlushesExecuted} (charts={coalescedChartBuilds}), coalesced={coalescer.CoalescedCount}, maxPendingKeys={coalescer.MaxPendingKeys}, allocated={coalescedAllocBytes:N0} B ({coalescedAllocBytes / (double)BurstObservationCount:F1} B/obs)");

        Assert.That(coalescer.ObservationsIngested, Is.EqualTo(BurstObservationCount));
        Assert.That(coalescer.MaxPendingKeys, Is.LessThanOrEqualTo(keys.Length));
        Assert.That(coalescer.UiFlushesExecuted, Is.LessThanOrEqualTo(6)); // <= 1 initial + 4 windows + 1 final flush
        Assert.That(coalescer.CoalescedCount, Is.GreaterThan(BurstObservationCount - 100));
        Assert.That(coalescedAllocBytes, Is.LessThan(uncoalescedAllocBytes));
    }

    private static void Warmup(MeasurementChannelKey[] keys, ElmAcquisitionObservation[] observations)
    {
        var tracker = new ChannelFreshnessTracker("perf-burst");
        var coalescer = new BoundedUiUpdateCoalescer(
            TimeSpan.FromMilliseconds(50),
            batch =>
            {
                foreach (KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation> item in batch)
                {
                    tracker.RecordObservation(item.Key, item.Value);
                }

                _ = LiveChannelChartBuilder.Build(tracker, keys[0]);
            });

        for (int i = 0; i < 200; i++)
        {
            MeasurementChannelKey k = keys[i % keys.Length];
            tracker.RecordObservation(k, observations[i]);
            _ = LiveChannelChartBuilder.Build(tracker, k);
            coalescer.Enqueue(k, observations[i]);
        }

        coalescer.FlushPending();
    }

    private static ElmAcquisitionObservation CreateObservation(
        ElmApprovedOperation op,
        string sourceEcu,
        long mantissa,
        long sourceTicks)
    {
        byte pid = op.ExpectedParameterId ?? 0x0C;
        var measurement = new DecodedDiagnosticMeasurement(
            MeasurementChannelKey.ResolveSignalId(op),
            DiagnosticEntityKind.EcuCalculatedMeasurement,
            sourceEcu,
            0x01,
            pid,
            null,
            CapabilityAvailability.Supported,
            SampleValidity.Valid,
            "u",
            new FixedPointValue(mantissa, 0),
            "410C0000",
            "OVL-Perf",
            "1.0",
            "1.0",
            null);

        return new ElmAcquisitionObservation(
            op,
            DateTimeOffset.UnixEpoch,
            sourceTicks,
            sourceEcu,
            measurement,
            [],
            ElmResponseStatus.Ok,
            DiagnosticQueryOutcome.PositiveResponse,
            "7E8 04 41 0C 00 00",
            IsDurablyConfirmed: false);
    }
}
