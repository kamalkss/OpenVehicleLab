using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Derived;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Collects what one rule says and applies the limits that no rule may break: cited thresholds and confidence.</summary>
internal sealed class RuleOutput(DiagnosticRuleMetadata rule, RuleThresholdPack pack)
{
    /// <summary>From this many readings on, one bad reading is an unlikely explanation.</summary>
    public const int RepeatedReadings = 3;

    private readonly Dictionary<string, RuleThresholdSpec> _limits = new(StringComparer.Ordinal);

    public List<ProductionDiagnosticFinding> Findings { get; } = [];

    public List<RuleNotAssessedEntry> NotAssessed { get; } = [];

    /// <summary>True once the rule judged something, whether or not it found anything.</summary>
    public bool Judged { get; private set; }

    /// <summary>False when no check of this rule has a usable limit.</summary>
    public bool ReadLimits()
    {
        foreach (RuleThresholdRequirement requirement in rule.Thresholds)
        {
            if (pack.Find(rule.RuleId, requirement, out string? why) is { } limit)
            {
                _limits[requirement.Name] = limit;
            }
            else
            {
                NotAssessed.Add(new(rule.RuleId, rule.Version, $"{requirement.Name}: this check is off because {why}", [requirement.Name]));
            }
        }

        foreach (string lowest in _limits.Keys.ToArray())
        {
            if (RuleThresholdPack.HighestFor(lowest) is { } highest && Limit(highest) is { } top && _limits[lowest].Value >= top.Value)
            {
                foreach (string name in new[] { lowest, highest })
                {
                    _limits.Remove(name);
                    NotAssessed.Add(new(rule.RuleId, rule.Version, $"{name}: this check is off because {lowest} must be below {highest}", [name]));
                }
            }
        }

        return !rule.RequiresCitedThresholds || _limits.Count > 0;
    }

    public RuleThresholdSpec? Limit(string name) => _limits.GetValueOrDefault(name);

    public void Passed() => Judged = true;

    public void CouldNotJudge(RuleScope? scope, string reason, params string[] missing) =>
        NotAssessed.Add(new(rule.RuleId, rule.Version, reason, [.. missing], scope?.Ecu, scope?.SegmentId));

    /// <summary>Notes the missing inputs of an ECU that has at least one of them. Returns true when the check cannot go on.</summary>
    public bool Lacks(RuleScope scope, params string[] signalIds)
    {
        if (scope.Live.DescribeMissing([.. signalIds]) is not { } missing)
        {
            return false;
        }

        if (signalIds.Any(scope.Live.Mentions))
        {
            CouldNotJudge(scope, missing, [.. signalIds.Where(id => scope.Get(id).Count == 0)]);
        }

        return true;
    }

    public void Found(RuleScope scope, RuleFindingText text, string summary, DiagnosticFindingConfidence confidence,
        IEnumerable<DiagnosticEvidenceReference> evidence, RuleThresholdSpec? limit = null) =>
        Found(scope.Ecu, scope.SegmentId, text, summary, confidence, evidence, limit);

    public void Found(string source, int segmentId, RuleFindingText text, string summary, DiagnosticFindingConfidence confidence,
        IEnumerable<DiagnosticEvidenceReference> evidence, RuleThresholdSpec? limit = null)
    {
        Judged = true;

        // Only the car's own judgement (R1, R3), or R2 with its several sessions, may ever be High.
        DiagnosticFindingConfidence capped = confidence == DiagnosticFindingConfidence.High && rule.RuleId is not ("R1" or "R2" or "R3")
            ? DiagnosticFindingConfidence.Medium
            : confidence;
        Findings.Add(new(
            rule.RuleId,
            rule.Version,
            text.Title,
            summary,
            capped,
            source,
            segmentId,
            limit is null ? text.FixedLimit : $"{limit.ThresholdName} = {Number(limit.Value)} {limit.Unit}",
            limit is null ? rule.ThresholdSourceSummary : $"{limit.Source}; {limit.Citation}",
            [.. evidence.Distinct()],
            text.OtherExplanations,
            text.NextChecks,
            text.Limitations));
    }

    public static DiagnosticFindingConfidence ByCount(int readings) =>
        readings >= RepeatedReadings ? DiagnosticFindingConfidence.Medium : DiagnosticFindingConfidence.Low;

    public static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    public static IEnumerable<DiagnosticEvidenceReference> References(IEnumerable<DerivedInputReading> readings) => readings.Select(static r => r.Reference);
}
