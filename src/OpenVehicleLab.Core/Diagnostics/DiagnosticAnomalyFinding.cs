using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of a deterministic diagnostic rule, linking supporting evidence references, alternatives, and gaps.</summary>
public sealed record DiagnosticAnomalyFinding(
    string RuleId,
    string RuleVersion,
    bool IsSyntheticDemonstration,
    string Title,
    string Summary,
    ImmutableArray<string> SupportingEvidence,
    ImmutableArray<string> ContradictoryOrAlternativeExplanations,
    ImmutableArray<string> MissingEvidence,
    string Limitations,
    ImmutableArray<DiagnosticEvidenceReference> EvidenceReferences = default);
