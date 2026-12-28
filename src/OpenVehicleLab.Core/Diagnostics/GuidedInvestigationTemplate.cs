using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Structured fault-family investigation template associating competing causes with scan signals and external checks.</summary>
public sealed record GuidedInvestigationTemplate(
    string TemplateId,
    string FamilyTitle,
    ImmutableArray<string> ApplicableCodes,
    string ReportedConditionSummary,
    string TemplateVersion,
    ImmutableArray<string> PrioritySignalIds,
    ImmutableArray<string> ExternalMeasurements,
    ImmutableArray<GuidedInvestigationHypothesis> Hypotheses,
    ImmutableArray<DiagnosticSourceReference> References);
