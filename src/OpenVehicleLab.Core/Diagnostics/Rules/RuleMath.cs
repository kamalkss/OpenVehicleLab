using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Small steps the physics rules share.</summary>
internal static class RuleMath
{
    public static readonly TimeSpan Together = TimeSpan.FromSeconds(2);

    public static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }

    /// <summary>Each reading of the first signal with the reading of the second closest to it, when within 2 s.</summary>
    public static List<(DerivedInputReading First, DerivedInputReading Second)> Pairs(RuleScope scope, string first, string second)
    {
        var pairs = new List<(DerivedInputReading, DerivedInputReading)>();
        foreach (DerivedInputReading reading in scope.Get(first))
        {
            if (scope.Live.Nearest(second, reading.Ticks, Together) is { } other)
            {
                pairs.Add((reading, other));
            }
        }

        return pairs;
    }

    public static IEnumerable<DiagnosticEvidenceReference> References(
        IEnumerable<(DerivedInputReading First, DerivedInputReading Second)> pairs) =>
        pairs.SelectMany(static p => new[] { p.First.Reference, p.Second.Reference });

    /// <summary>A finding when the value is over the supplied limit, otherwise the check counts as done.</summary>
    public static void Over(RuleScope scope, RuleOutput output, RuleThresholdSpec limit, decimal value, RuleFindingText text, string summary,
        DiagnosticFindingConfidence confidence, IEnumerable<DiagnosticEvidenceReference> evidence)
    {
        if (value > limit.Value)
        {
            output.Found(scope, text, summary, confidence, evidence, limit);
        }
        else
        {
            output.Passed();
        }
    }
}
