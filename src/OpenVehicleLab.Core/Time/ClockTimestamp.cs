using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Time;

/// <summary>
/// Monotonic ticks scoped to a specific registered ClockSegment.
/// </summary>
public readonly record struct ClockTimestamp
{
    public ClockTimestamp(int segmentId, long ticks)
    {
        if (segmentId <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(segmentId),
                segmentId,
                "Segment ID must be positive."
            );
        }

        SegmentId = segmentId;
        Ticks = ticks;
        IsInitialized = true;
    }

    public int SegmentId { get; }
    public long Ticks { get; }
    public bool IsInitialized { get; }
}
