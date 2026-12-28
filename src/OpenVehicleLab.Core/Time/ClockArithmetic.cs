using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Time;

public static class ClockArithmetic
{
    /// <summary>
    /// Computes checked tick delta (later - earlier) within the same clock segment.
    /// Throws InvalidOperationException if segments differ.
    /// </summary>
    public static long DeltaTicks(ClockTimestamp earlier, ClockTimestamp later)
    {
        if (!earlier.IsInitialized)
        {
            throw new ArgumentException("Timestamp must be initialized.", nameof(earlier));
        }

        if (!later.IsInitialized)
        {
            throw new ArgumentException("Timestamp must be initialized.", nameof(later));
        }

        if (earlier.SegmentId != later.SegmentId)
        {
            throw new InvalidOperationException(
                $"Cannot subtract timestamps from different clock segments ({earlier.SegmentId} vs {later.SegmentId})."
            );
        }

        return checked(later.Ticks - earlier.Ticks);
    }
}
