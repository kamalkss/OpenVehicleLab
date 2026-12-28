using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Bounded summary of a raw CAN projection. Counts are exact; listings are capped and say so.</summary>
public sealed record CanFrameProjectionSummary(
    string SessionId,
    EvidenceOrigin Origin,
    ProvenanceVerification Verification,
    long CommitCursor,
    long RecordCount,
    long ValidFrameCount,
    long InvalidEnvelopeCount,
    long UnsupportedFormatCount,
    long ErrorFrameCount,
    long EvidenceRecordCount,
    ImmutableArray<long> EvidenceRecordAppendIndices,
    long GapRecordCount,
    long OtherRecordCount,
    long RowsNotRetained,
    long KeyOverflowFrameCount,
    ImmutableArray<CanFrameKeySummary> Keys,
    string EvidenceDigest,
    CanSequenceProjectionSummary? SequenceSummary = null)
{
    public long RowCount => ValidFrameCount + InvalidEnvelopeCount + UnsupportedFormatCount;
}
