using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>One versioned rule. Any change to what it flags needs a new <paramref name="Version"/>.</summary>
/// <param name="ThresholdSourceSummary">Where the limits come from.</param>
/// <param name="Thresholds">The cited limits the rule needs. Each one switches on its own check. Empty for rules without them.</param>
public sealed record DiagnosticRuleMetadata(
    string RuleId,
    string Version,
    string DisplayName,
    bool RequiresCitedThresholds,
    string ThresholdSourceSummary,
    ImmutableArray<string> RequiredSignals,
    ImmutableArray<RuleThresholdRequirement> Thresholds);
