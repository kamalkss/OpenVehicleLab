using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Deterministic offline synthetic OBD source exercising multi-ECU fault and freeze-frame attribution (SB19):
/// Stored (0x03), Pending (0x07), and Permanent (0x0A) DTCs across two ECUs (7E8 and 7E9) sharing P0301,
/// with one matching freeze frame (0x02) on 7E8 only, an unavailable freeze frame (NRC 0x12) on 7E9,
/// a freeze-frame PID timeout, and a malformed freeze-frame payload.
/// </summary>
public sealed class SyntheticFaultAttributionSource : IObservationSource
{
    public const string ScenarioId = "obd-fault-attribution-demo";
    public const string ScenarioVersion = "1.0";
    public const string SourceId = "ovl.simulation.obd-fault-attribution-demo";
    public const string SourceVersion = "1.0.0";

    private readonly ulong _seed;
    private readonly SingleUseSourceGuard _guard = new();

    public SyntheticFaultAttributionSource(ulong seed = 19UL)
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
            expectedObservationCount: 12);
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

        var segment = new ClockSegment(
            segmentId: 1,
            sourceId: SourceId,
            clockKind: "device-monotonic",
            tickFrequencyHz: 1_000_000,
            bootId: $"synthetic-fault-attr-boot-{_seed}",
            resolutionTicks: 1);
        yield return new ClockSegmentAnnouncement(segment);

        (string Ecu, byte Service, byte? Param, byte? Frame, ObdRawPayloadKind Kind, string Context, byte[] Payload)[] sequence =
        [
            // ECU A (7E8): Stored (03), Pending (07), Permanent (0A) P0301 + matching Freeze Frame #0 (P0301, ECT=85C, RPM=1000)
            ("7E8", 0x03, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x43, 0x01, 0x03, 0x01]),
            ("7E8", 0x07, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x47, 0x01, 0x03, 0x01]),
            ("7E8", 0x0A, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x4A, 0x01, 0x03, 0x01]),
            ("7E8", 0x02, 0x02, 0x00, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x42, 0x02, 0x00, 0x03, 0x01]),
            ("7E8", 0x02, 0x05, 0x00, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x42, 0x05, 0x00, 0x7D]),
            ("7E8", 0x02, 0x0C, 0x00, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x42, 0x0C, 0x00, 0x0F, 0xA0]),

            // ECU B (7E9): Stored P0301 (same code as 7E8), Pending P0700, Permanent P0700
            ("7E9", 0x03, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x43, 0x01, 0x03, 0x01]),
            ("7E9", 0x07, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x47, 0x01, 0x07, 0x00]),
            ("7E9", 0x0A, null, null, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x4A, 0x01, 0x07, 0x00]),

            // ECU B (7E9): Unavailable freeze frame (NRC 0x12), Timeout on PID 0x0C, Malformed/truncated PID 0x05
            ("7E9", 0x02, 0x02, 0x00, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x7F, 0x02, 0x12]),
            ("7E9", 0x02, 0x0C, 0x00, ObdRawPayloadKind.QueryTimeout, "synthetic-iso15765-4", []),
            ("7E9", 0x02, 0x05, 0x00, ObdRawPayloadKind.CompleteApplicationPayload, "synthetic-iso15765-4", [0x42, 0x05, 0x00]),
        ];

        long ticks = 10_000;
        for (int i = 0; i < sequence.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = sequence[i];
            var envelope = new ObdRawEnvelopeV1(
                item.Kind,
                ProvenanceVerification.SyntheticDeclared,
                item.Ecu,
                item.Service,
                item.Param,
                item.Frame,
                item.Context,
                [.. item.Payload]);

            ticks += 25_000;
            yield return new RawObservationEvent(
                new ClockTimestamp(1, ticks),
                envelope.Encode(),
                $"obd/ecu/{item.Ecu}",
                i + 1L);
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
