using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Deterministic offline synthetic OBD diagnostic source emitting multi-ECU ovl.obd.raw.v1 envelopes
/// (capability discovery, DTCs, freeze-frame association, live PIDs, negative response, Service 06, and a malformed payload)
/// for durable SQLite recording and replay verification.
/// </summary>
public sealed class SyntheticObdDiagnosticSource : IObservationSource
{
    public const string ScenarioId = "obd-diagnostic-demo";
    public const string ScenarioVersion = "1.0";
    public const string SourceId = "ovl.simulation.obd-diagnostic-demo";
    public const string SourceVersion = "1.0.0";

    private readonly ulong _seed;
    private readonly SingleUseSourceGuard _guard = new();

    public SyntheticObdDiagnosticSource(ulong seed = 42UL)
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
            expectedObservationCount: 15);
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
            bootId: $"synthetic-obd-boot-{_seed}",
            resolutionTicks: 1);
        yield return new ClockSegmentAnnouncement(segment);

        (string Ecu, byte Service, byte? Param, byte? Frame, string Context, byte[] Payload)[] sequence =
        [
            ("7E8", 0x01, 0x00, null, "synthetic-iso15765-4", [0x41, 0x00, 0x98, 0x1B, 0x00, 0x01]),
            ("7E8", 0x01, 0x20, null, "synthetic-iso15765-4", [0x41, 0x20, 0x00, 0x00, 0x00, 0x00]),
            ("7E8", 0x01, 0x01, null, "synthetic-iso15765-4", [0x41, 0x01, 0x81, 0x07, 0x65, 0x00]),
            ("7E8", 0x03, null, null, "synthetic-iso15765-4", [0x43, 0x01, 0x01, 0x18]),
            ("7E9", 0x07, null, null, "synthetic-iso15765-4", [0x47, 0x01, 0x07, 0x00]),
            ("7E8", 0x02, 0x02, 0x00, "synthetic-iso15765-4", [0x42, 0x02, 0x00, 0x01, 0x18]),
            ("7E8", 0x02, 0x05, 0x00, "synthetic-iso15765-4", [0x42, 0x05, 0x00, 0x00]),
            ("7E8", 0x02, 0x0C, 0x00, "synthetic-iso15765-4", [0x42, 0x0C, 0x00, 0x0C, 0x80]),
            ("7E8", 0x01, 0x05, null, "synthetic-iso15765-4", [0x41, 0x05, 0x00]),
            ("7E8", 0x01, 0x0F, null, "synthetic-iso15765-4", [0x41, 0x0F, 0x3E]),
            ("7E8", 0x01, 0x0C, null, "synthetic-iso15765-4", [0x41, 0x0C, 0x0D, 0x48]),
            ("7E8", 0x01, 0x42, null, "synthetic-iso15765-4", [0x41, 0x42, 0x37, 0x2D]),
            ("7E8", 0x01, 0x33, null, "synthetic-iso15765-4", [0x7F, 0x01, 0x12]),
            ("7E8", 0x03, null, null, "synthetic-iso15765-4", [0x43, 0x01, 0x01]),
            ("7E8", 0x06, null, null, "synthetic-iso15765-4", [0x46, 0x01, 0x01, 0x0A, 0x00, 0x64, 0x00, 0x00, 0x00, 0xC8]),
        ];

        long ticks = 10_000;
        for (int i = 0; i < sequence.Length; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = sequence[i];
            var envelope = new ObdRawEnvelopeV1(
                ObdRawPayloadKind.CompleteApplicationPayload,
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
