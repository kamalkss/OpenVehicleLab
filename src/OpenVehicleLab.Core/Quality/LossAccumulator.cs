namespace OpenVehicleLab.Core.Quality;

/// <summary>
/// Overflow-safe accumulator for stage-local known loss counts.
/// Never wraps or silently saturates an exact aggregate: when adding a valid positive count would
/// exceed <see cref="long.MaxValue"/>, marks <paramref name="hasUnknownLoss"/> true and preserves
/// the original stage-local records without throwing.
/// </summary>
internal static class LossAccumulator
{
    public static void AddKnown(
        ref long knownLostCount,
        ref bool hasUnknownLoss,
        long delta,
        ISet<string>? reasons = null)
    {
        if (delta <= 0)
        {
            return;
        }

        if (delta > long.MaxValue - knownLostCount)
        {
            hasUnknownLoss = true;
            reasons?.Add("UnknownSourceLoss");
            return;
        }

        knownLostCount += delta;
    }
}
