using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Versioned, source-backed diagnostic knowledge entry separated from raw DTC identity.</summary>
public sealed record DiagnosticKnowledgeEntry(
    string Code,
    DtcNamespace Namespace,
    string Title,
    string Summary,
    string KnowledgeVersion,
    string ReviewStatus,
    string ApplicableScope,
    ImmutableArray<string> PotentialCauses,
    ImmutableArray<string> RelatedComponents,
    ImmutableArray<string> RelatedSignals,
    ImmutableArray<string> OperatingConditions,
    ImmutableArray<string> SupportingObservations,
    ImmutableArray<string> ContradictoryObservations,
    ImmutableArray<string> MissingEvidence,
    ImmutableArray<string> RecommendedInvestigations,
    ImmutableArray<string> SafetyImplications,
    ImmutableArray<DiagnosticSourceReference> References);
