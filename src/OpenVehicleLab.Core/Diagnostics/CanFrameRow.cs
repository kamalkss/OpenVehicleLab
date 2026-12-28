using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One committed raw CAN record, bound to its original append index. Rows are never renumbered:
/// skipped neighbours (evidence records, quality events) leave gaps in the append sequence.
/// </summary>
/// <param name="Envelope">Decoded frame, or null when <paramref name="Validity"/> is not Valid.</param>
/// <param name="RawPayloadHead">First <see cref="MaxRetainedPayloadBytes"/> stored payload bytes, kept for the read-only detail view. Compare with <paramref name="PayloadLength"/> to see truncation.</param>
/// <param name="Key">Frame key, or null for an unreadable record. Error frames carry a key of type Error.</param>
public sealed record CanFrameRow(
    string SessionId,
    long AppendIndex,
    int SegmentId,
    long Ticks,
    long? SourceSequence,
    string? Channel,
    CanFrameValidity Validity,
    string? InvalidReason,
    string PayloadFormatId,
    int PayloadLength,
    CanRawEnvelopeV1? Envelope,
    CanFrameKey? Key,
    ImmutableArray<byte> RawPayloadHead = default)
{
    /// <summary>Upper bound of payload bytes kept per row, so retained rows stay small whatever was stored.</summary>
    public const int MaxRetainedPayloadBytes = 64;
}
