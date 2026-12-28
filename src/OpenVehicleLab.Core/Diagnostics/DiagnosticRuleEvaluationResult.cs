using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Holds findings alongside explicit NotAssessed / inconclusive rule notes when context is insufficient.</summary>
public sealed record DiagnosticRuleEvaluationResult(
    ImmutableArray<DiagnosticAnomalyFinding> Findings,
    ImmutableArray<string> InconclusiveAssessments);
