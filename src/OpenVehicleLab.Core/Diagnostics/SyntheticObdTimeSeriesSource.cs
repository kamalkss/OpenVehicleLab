using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Richer offline synthetic time-series diagnostic source across two clock segments, including
/// a declared acquisition gap, an intentional malformed mid-series payload, expanded SAE J1979 PIDs
/// (Fuel-System Status PID 0x03, Fuel Rail Pressure PID 0x23, Wideband O2/AFR PID 0x24, Catalyst Temp PID 0x3C),
/// Bank 1 vs Bank 2 fuel-trim divergence, and multi-ECU DTCs for Desktop workbench verification.
/// </summary>
public sealed class SyntheticObdTimeSeriesSource : IObservationSource
{
    public const string ScenarioId = "obd-workbench-timeseries-demo";
    public const string ScenarioVersion = "1.0";
    public const string SourceId = "ovl.simulation.obd-workbench-timeseries";
    public const string SourceVersion = "1.0.0";

    private readonly ulong _seed;
    private readonly SingleUseSourceGuard _guard = new();

    public SyntheticObdTimeSeriesSource(ulong seed = 101UL)
    {
        _seed = seed;
        Descriptor = new SourceDescriptor(
            new Provenance(
                EvidenceOrigin.Synthetic,
                AcquisitionMethod.Generator,
                ProvenanceVerification.SyntheticDeclared,
                SourceId,
                SourceVersion,
                generatorId: SourceId,
                generatorVersion: SourceVersion,
                scenarioId: ScenarioId,
                scenarioVersion: ScenarioVersion,
                scenarioContentHash: null,
                seed: seed),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: null);
    }

    public SourceDescriptor Descriptor { get; }

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadCoreAsync(cancellationToken, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken)
    {
        _guard.AcquireForEnumeration();
        using CancellationTokenSource? linkedCts =
            readToken.CanBeCanceled && enumeratorToken.CanBeCanceled && readToken != enumeratorToken
                ? CancellationTokenSource.CreateLinkedTokenSource(readToken, enumeratorToken)
                : null;
        CancellationToken ct = linkedCts?.Token ?? (readToken.CanBeCanceled ? readToken : enumeratorToken);

        // Segment 1: Ignition cycle 1 (cold start -> initial fault) with 1 MHz monotonic clock.
        var seg1 = new ClockSegment(1, SourceId, "device-monotonic", 1_000_000, $"sim-boot-{_seed}-a", 1);
        yield return new ClockSegmentAnnouncement(seg1);

        long seq = 0;
        (string Ecu, byte Service, byte? Param, byte? Frame, long TickOffsetUs, byte[] Payload)[] seg1Items =
        [
            ("7E8", 0x01, 0x00, null, 100_000, [0x41, 0x00, 0xFF, 0xBF, 0x80, 0x01]),
            ("7E8", 0x01, 0x20, null, 150_000, [0x41, 0x20, 0x70, 0x00, 0x00, 0x11]),
            ("7E8", 0x01, 0x40, null, 200_000, [0x41, 0x40, 0x58, 0x10, 0x00, 0x00]),
            ("7E8", 0x01, 0x01, null, 250_000, [0x41, 0x01, 0x81, 0x07, 0x65, 0x00]),
            ("7E8", 0x01, 0x03, null, 300_000, [0x41, 0x03, 0x02, 0x02]),
            ("7E8", 0x03, null, null, 350_000, [0x43, 0x01, 0x01, 0x71]),
            ("7E9", 0x07, null, null, 400_000, [0x47, 0x01, 0x07, 0x00]),
            ("7E8", 0x02, 0x02, 0x00, 450_000, [0x42, 0x02, 0x00, 0x01, 0x71]),
            ("7E8", 0x02, 0x05, 0x00, 480_000, [0x42, 0x05, 0x00, 0x7D]),
            ("7E8", 0x02, 0x0C, 0x00, 500_000, [0x42, 0x0C, 0x00, 0x0E, 0x10]),

            // Multi-point RPM + Coolant time series across Segment 1
            ("7E8", 0x01, 0x0C, null, 1_000_000, [0x41, 0x0C, 0x0C, 0x80]), // 800 rpm
            ("7E8", 0x01, 0x05, null, 1_050_000, [0x41, 0x05, 0x4E]),       // 38 degC
            ("7E8", 0x01, 0x0C, null, 2_000_000, [0x41, 0x0C, 0x11, 0x94]), // 1125 rpm
            ("7E8", 0x01, 0x05, null, 2_050_000, [0x41, 0x05, 0x55]),       // 45 degC
            ("7E8", 0x01, 0x0C, null, 3_000_000, [0x41, 0x0C, 0x1B, 0x58]), // 1750 rpm
            // Intentional truncated RPM payload at t=4.0s to demonstrate visible invalid marker without smoothing across
            ("7E8", 0x01, 0x0C, null, 4_000_000, [0x41, 0x0C, 0x1A]),
            ("7E8", 0x01, 0x0C, null, 5_000_000, [0x41, 0x0C, 0x17, 0x70]), // 1500 rpm
            ("7E8", 0x01, 0x05, null, 5_050_000, [0x41, 0x05, 0x64]),       // 60 degC
        ];

        for (int i = 0; i < seg1Items.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = seg1Items[i];
            if (item.TickOffsetUs == 5_000_000)
            {
                // Inject an explicit KnownGap event before t=5.0s RPM so the chart draws a visible gap discontinuity.
                yield return new QualityEvent(
                    new ClockTimestamp(1, 4_500_000),
                    QualityKind.KnownGap,
                    "synthetic-demo-bus-drop",
                    knownCount: 1,
                    channel: "obd/ecu/7E8");
            }

            seq++;
            yield return EmitEnvelope(1, item.TickOffsetUs, item.Ecu, item.Service, item.Param, item.Frame, item.Payload, seq);
        }

        // Segment 2: Separate ignition cycle / clock domain after warm-up + fuel trim & wideband O2 readings.
        var seg2 = new ClockSegment(2, SourceId, "device-monotonic", 1_000_000, $"sim-boot-{_seed}-b", 1);
        yield return new ClockSegmentAnnouncement(seg2);

        (string Ecu, byte Service, byte? Param, byte? Frame, long TickOffsetUs, byte[] Payload)[] seg2Items =
        [
            ("7E8", 0x01, 0x0C, null, 200_000, [0x41, 0x0C, 0x0B, 0xB8]),   // 750 rpm
            ("7E8", 0x01, 0x05, null, 250_000, [0x41, 0x05, 0x81]),         // 89 degC
            ("7E8", 0x01, 0x0F, null, 300_000, [0x41, 0x0F, 0x41]),         // 25 degC
            ("7E8", 0x01, 0x06, null, 400_000, [0x41, 0x06, 0x8D]),         // STFT B1 ~ +10.16%
            ("7E8", 0x01, 0x07, null, 420_000, [0x41, 0x07, 0x99]),         // LTFT B1 ~ +19.53%
            ("7E8", 0x01, 0x08, null, 440_000, [0x41, 0x08, 0x80]),         // STFT B2 = 0.00%
            ("7E8", 0x01, 0x09, null, 460_000, [0x41, 0x09, 0x81]),         // LTFT B2 ~ +0.78% (triggers Bank 1/2 imbalance rule!)
            ("7E8", 0x01, 0x23, null, 500_000, [0x41, 0x23, 0x01, 0x90]),   // Fuel rail gauge pressure = 4000 kPa
            ("7E8", 0x01, 0x24, null, 550_000, [0x41, 0x24, 0x88, 0x00, 0x60, 0x00]), // Wideband lambda ~1.0625
            ("7E8", 0x01, 0x3C, null, 600_000, [0x41, 0x3C, 0x17, 0x70]),   // Cat B1S1 = 560.0 degC
            ("7E8", 0x01, 0x42, null, 650_000, [0x41, 0x42, 0x37, 0x2D]),   // Voltage = 14.125 V
            ("7E8", 0x01, 0x44, null, 700_000, [0x41, 0x44, 0x80, 0x00]),   // Commanded equiv ratio = 1.0000
            ("7E8", 0x01, 0x4C, null, 750_000, [0x41, 0x4C, 0x2B]),         // Commanded throttle = 16.86%
            ("7E8", 0x01, 0x0C, null, 1_200_000, [0x41, 0x0C, 0x0B, 0x54]), // 725 rpm
            ("7E8", 0x01, 0x0C, null, 2_200_000, [0x41, 0x0C, 0x0C, 0x1C]), // 775 rpm
        ];

        foreach (var item in seg2Items)
        {
            ct.ThrowIfCancellationRequested();
            seq++;
            yield return EmitEnvelope(2, item.TickOffsetUs, item.Ecu, item.Service, item.Param, item.Frame, item.Payload, seq);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static RawObservationEvent EmitEnvelope(
        int segmentId,
        long ticks,
        string ecu,
        byte service,
        byte? param,
        byte? frame,
        byte[] payload,
        long seq)
    {
        var env = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            ProvenanceVerification.SyntheticDeclared,
            ecu,
            service,
            param,
            frame,
            "synthetic-iso15765-4",
            [.. payload]);
        return new RawObservationEvent(
            new ClockTimestamp(segmentId, ticks),
            env.Encode(),
            $"obd/ecu/{ecu}",
            seq);
    }
}
