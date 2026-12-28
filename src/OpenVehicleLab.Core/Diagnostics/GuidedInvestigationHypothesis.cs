using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Single competing physical/electrical hypothesis inside a guided diagnostic investigation.</summary>
public sealed record GuidedInvestigationHypothesis(
    string HypothesisId,
    string Title,
    string FaultMechanism,
    ImmutableArray<string> RelevantSignals,
    ImmutableArray<string> SupportingCriteria,
    ImmutableArray<string> ContradictingCriteria,
    ImmutableArray<string> ExternalTests,
    InvestigationHypothesisStatus SuggestedStatus,
    ImmutableArray<string> ObservedSupportingEvidence,
    ImmutableArray<string> ObservedContradictingEvidence,
    ImmutableArray<string> MissingEvidence,
    ImmutableArray<DiagnosticEvidenceReference> EvidenceReferences);
