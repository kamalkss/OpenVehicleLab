using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Evaluated guided diagnostic investigation for a specific reported/manual DTC against one investigation report.
/// Distinguishes scan-tool observations from external ("front door") checks and never emits numeric confidence scores.
/// </summary>
public sealed record GuidedInvestigationEvaluation(
    string DisplayCode,
    string? ReportingEcu,
    string RawCodeHex,
    string TemplateId,
    string TemplateVersion,
    string FamilyTitle,
    string ReportedCondition,
    ImmutableArray<GuidedInvestigationHypothesis> Hypotheses,
    ImmutableArray<string> AvailableMeasurements,
    ImmutableArray<string> MissingMeasurements,
    ImmutableArray<string> ExternalChecksRequired,
    ImmutableArray<string> FreezeFrameSummaries,
    ImmutableArray<DiagnosticSourceReference> TechnicalReferences,
    ImmutableArray<DiagnosticEvidenceReference> LinkedEvidenceReferences,
    string CurrentConclusionSummary,
    ImmutableArray<string> ExplicitLimitations);
