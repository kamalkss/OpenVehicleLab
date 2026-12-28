using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Time;

public static class FreshnessEvaluator
{
    /// <summary>
    /// Computes view-time freshness relative to a reference clock and explicit threshold (inclusive).
    /// Incompatible clock segments or uninitialized timestamps yield Indeterminate.
    /// </summary>
    public static Freshness Evaluate(
        ClockTimestamp observationTime,
        ClockTimestamp referenceTime,
        long maxAgeTicks
    )
    {
        if (maxAgeTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxAgeTicks),
                maxAgeTicks,
                "Max age threshold must not be negative."
            );
        }

        if (!observationTime.IsInitialized || !referenceTime.IsInitialized)
        {
            return Freshness.Indeterminate;
        }

        if (observationTime.SegmentId != referenceTime.SegmentId)
        {
            return Freshness.Indeterminate;
        }

        if (referenceTime.Ticks < observationTime.Ticks)
        {
            return Freshness.Indeterminate;
        }

        ulong age = unchecked((ulong)referenceTime.Ticks - (ulong)observationTime.Ticks);
        return age <= (ulong)maxAgeTicks ? Freshness.Fresh : Freshness.Stale;
    }
}
