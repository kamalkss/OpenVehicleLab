using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>The limits a caller supplies. This project ships none, so <see cref="Empty"/> is the default.</summary>
public sealed record RuleThresholdPack(ImmutableArray<RuleThresholdSpec> Thresholds)
{
    public static RuleThresholdPack Empty { get; } = new([]);

    /// <summary>The name of the limit that a lowest limit must stay below, or null for any other limit.</summary>
    internal static string? HighestFor(string name) => name.StartsWith("min_", StringComparison.Ordinal) ? "max_" + name[4..] : null;

    /// <summary>
    /// The one usable limit of this name, or null with the reason. Two different cited values are refused: choosing one
    /// would be a guess.
    /// </summary>
    internal RuleThresholdSpec? Find(string ruleId, RuleThresholdRequirement requirement, out string? why)
    {
        RuleThresholdSpec[] named = Thresholds.IsDefaultOrEmpty
            ? []
            : [.. Thresholds.Where(t => t.RuleId == ruleId && t.ThresholdName == requirement.Name)];
        RuleThresholdSpec[] cited = [.. named.Where(static t => t.IsCited)];
        why = named.Length == 0 ? "no limit was given"
            : cited.Length == 0 ? "the limit has no source or citation"
            : cited.Any(t => !requirement.AllowedUnits.Contains(t.Unit)) ? $"the limit is not in {string.Join(" or ", requirement.AllowedUnits)}"
            : cited.Any(static t => t.Value <= 0m) ? "the limit is not above zero"
            : cited.Select(static t => (t.Value, t.Unit)).Distinct().Count() > 1 ? "two different limits were given"
            : null;
        return why is null ? cited[0] : null;
    }
}
