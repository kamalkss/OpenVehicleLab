using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;

namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Immutable batch of validated clock segments and records submitted to <see cref="ISessionWriter"/>.
/// Snapshots input lists into <see cref="ImmutableArray{T}"/> on construction so post-submission caller
/// mutation cannot alter a queued batch while preserving <see cref="IReadOnlyList{T}"/> source compatibility.
/// </summary>
public sealed record EvidenceBatch
{
    public EvidenceBatch(
        long ExpectedPreviousCursor,
        IReadOnlyList<RegisteredClockSegment> NewClockSegments,
        IReadOnlyList<AssembledRecord> Records,
        long EstimatedPayloadBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ExpectedPreviousCursor);
        ArgumentNullException.ThrowIfNull(NewClockSegments);
        ArgumentNullException.ThrowIfNull(Records);
        ArgumentOutOfRangeException.ThrowIfNegative(EstimatedPayloadBytes);

        this.ExpectedPreviousCursor = ExpectedPreviousCursor;
        ImmutableArray<RegisteredClockSegment> segs = ImmutableArray.CreateRange(NewClockSegments);
        foreach (RegisteredClockSegment seg in segs)
        {
            if (seg is null)
            {
                throw new ArgumentException("NewClockSegments must not contain null entries.", nameof(NewClockSegments));
            }
        }

        ImmutableArray<AssembledRecord> recs = ImmutableArray.CreateRange(Records);
        foreach (AssembledRecord rec in recs)
        {
            if (rec is null)
            {
                throw new ArgumentException("Records must not contain null entries.", nameof(Records));
            }
        }

        this.NewClockSegments = segs;
        this.Records = recs;
        this.EstimatedPayloadBytes = EstimatedPayloadBytes;
    }

    public long ExpectedPreviousCursor { get; }
    public IReadOnlyList<RegisteredClockSegment> NewClockSegments { get; }
    public IReadOnlyList<AssembledRecord> Records { get; }
    public long EstimatedPayloadBytes { get; }
}
