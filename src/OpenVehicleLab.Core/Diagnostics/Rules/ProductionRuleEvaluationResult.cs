using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>What the rules found, what they could not judge, and which rules are off because they have no cited limit.</summary>
public sealed record ProductionRuleEvaluationResult(
    ImmutableArray<ProductionDiagnosticFinding> Findings,
    ImmutableArray<RuleNotAssessedEntry> NotAssessed,
    ImmutableArray<string> DisabledUnsourcedRules,
    string Summary);
