namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Exact decimal statistics that a single odd value cannot move far. The formulas are on <see cref="BaselineEnvelope"/>.</summary>
internal static class BaselineStatistics
{
    /// <summary>Weights such as 1/3 are rounded in the last digit. This keeps an exact share from being missed by that.</summary>
    private const decimal Rounding = 0.000_000_000_000_001m;

    public static decimal Median(IEnumerable<decimal> values) => Quantile([.. values.Order()], 0.5m);

    /// <param name="sessions">The readings of each recording. None may be empty.</param>
    public static BaselineEnvelope Envelope(IReadOnlyList<decimal[]> sessions)
    {
        decimal[] medians = [.. sessions.Select(Median).Order()];
        decimal median = Quantile(medians, 0.5m);
        decimal q1 = Quantile(medians, 0.25m);
        decimal q3 = Quantile(medians, 0.75m);
        (decimal Value, decimal Weight)[] pooled = [.. sessions.SelectMany(static s => s.Select(v => (v, 1m / s.Length))).OrderBy(static p => p.Item1)];
        return new(sessions.Count, pooled.Length, median, q1, q3, q3 - q1, Median(medians.Select(m => Math.Abs(m - median))),
            Share(pooled, 0.05m * sessions.Count), Share(pooled, 0.95m * sessions.Count), pooled[0].Value, pooled[^1].Value);
    }

    private static decimal Quantile(decimal[] sorted, decimal share)
    {
        decimal position = share * (sorted.Length - 1);
        int below = (int)position;
        return below + 1 == sorted.Length ? sorted[below] : sorted[below] + ((sorted[below + 1] - sorted[below]) * (position - below));
    }

    /// <summary>The lowest reading at which the summed weight reaches the wanted one.</summary>
    private static decimal Share((decimal Value, decimal Weight)[] sorted, decimal wanted)
    {
        decimal sum = 0m;
        foreach ((decimal value, decimal weight) in sorted)
        {
            sum += weight;
            if (sum + Rounding >= wanted)
            {
                return value;
            }
        }

        return sorted[^1].Value;
    }
}
