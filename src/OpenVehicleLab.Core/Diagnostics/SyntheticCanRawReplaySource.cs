using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Deterministic offline synthetic raw CAN source for SB07 replay. It is declared synthetic and is never a capture.
/// It emits <c>ovl.can.raw.v1</c> envelopes built with <see cref="CanRawEnvelopeV1.Encode"/>, one adapter evidence
/// record between two frames, an unsupported raw format and an invalid envelope. It constructs no serial port or adapter.
/// </summary>
public sealed class SyntheticCanRawReplaySource : IObservationSource
{
    public const string SourceId = "ovl.simulation.can-raw-replay";
    public const string SourceVersion = "1.0.0";
    public const string ScenarioId = "can-raw-replay-demo";
    public const string ScenarioVersion = "1.0";
    public const string EvidenceFormatId = "ovl.synthetic.evidence.v1";
    public const string UnsupportedFormatId = "ovl.can.raw.v2";
    public const long TickFrequencyHz = 1_000_000;

    private readonly SingleUseSourceGuard _guard = new();

    public SyntheticCanRawReplaySource()
    {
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
                seed: 7UL),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: 13);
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

    private static OwnedBytes Frame(uint id, bool extended, bool rtr, bool error, byte dlc, params byte[] data) =>
        new CanRawEnvelopeV1(1, id, extended, rtr, error, dlc, [.. data]).Encode();

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken)
    {
        _guard.AcquireForEnumeration();
        using CancellationTokenSource? linked =
            readToken.CanBeCanceled && enumeratorToken.CanBeCanceled && readToken != enumeratorToken
                ? CancellationTokenSource.CreateLinkedTokenSource(readToken, enumeratorToken)
                : null;
        CancellationToken ct = linked?.Token ?? (readToken.CanBeCanceled ? readToken : enumeratorToken);

        var segment = new ClockSegment(1, SourceId, "device-monotonic", TickFrequencyHz, bootId: "synthetic-can-boot-7", resolutionTicks: 1);
        yield return new ClockSegmentAnnouncement(segment);

        // Ticks never decrease. Standard 0x100 at 0/10,000/20,000 us is exactly 100 Hz. The evidence record sits
        // between the extended frame at 15,000 and the standard frame at 20,000.
        (long Ticks, bool IsEvidence, OwnedBytes Payload)[] steps =
        [
            (0, false, Frame(0x100, false, false, false, 2, 0xFE, 0xFF)),
            (5_000, false, Frame(0x100, true, false, false, 4, 0x03, 0x41, 0x0C, 0x7F)),
            (10_000, false, Frame(0x100, false, false, false, 2, 0xFF, 0xFF)),
            (15_000, false, Frame(0x100, true, false, false, 4, 0x03, 0x41, 0x0C, 0x7F)),
            (17_000, true, OwnedBytes.CopyFrom(EvidenceFormatId, "synthetic failed exchange"u8.ToArray())),
            (20_000, false, Frame(0x100, false, false, false, 2, 0x00, 0x00)),
            (21_000, false, Frame(0x200, false, true, false, 8)),
            (22_000, false, Frame(0x300, false, false, false, 0)),
            (22_000, false, Frame(0x300, false, false, false, 0)),
            (23_000, false, OwnedBytes.CopyFrom(UnsupportedFormatId, [0x01, 0x02, 0x03])),
            (30_000, false, Frame(0x400, false, false, false, 1, 0x11)),
            (31_000, false, OwnedBytes.CopyFrom(CanRawEnvelopeV1.FormatId, [0x4F, 0x56, 0x4C])),
            (40_000, false, Frame(0x400, false, false, false, 1, 0x22)),
            (41_000, false, Frame(0x000, false, false, true, 0)),
        ];

        long sequence = 0;
        foreach ((long ticks, bool isEvidence, OwnedBytes payload) in steps)
        {
            ct.ThrowIfCancellationRequested();
            sequence++;
            var timestamp = new ClockTimestamp(1, ticks);
            if (isEvidence)
            {
                yield return new EvidenceEvent(timestamp, payload, "can/synthetic/evidence", sequence);
            }
            else
            {
                yield return new RawObservationEvent(timestamp, payload, "can/synthetic/bus1", sequence);
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }
}
