using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// Something a rule noticed, with its evidence and what else could explain it. It never names a part as the confirmed cause.
/// </summary>
/// <param name="ClockSegmentId">The clock of the evidence. All of it comes from this one clock and <paramref name="SourceEcu"/>.</param>
/// <param name="EvidenceReferences">The readings used. A comparison between sessions also lists those of earlier sessions.</param>
/// <param name="NextCheapestChecks">What to do next, cheapest and safest first.</param>
public sealed record ProductionDiagnosticFinding(
    string RuleId,
    string RuleVersion,
    string Title,
    string Summary,
    DiagnosticFindingConfidence Confidence,
    string SourceEcu,
    int ClockSegmentId,
    string? ThresholdUsed,
    string? ThresholdSource,
    ImmutableArray<DiagnosticEvidenceReference> EvidenceReferences,
    ImmutableArray<string> CompetingHypotheses,
    ImmutableArray<string> NextCheapestChecks,
    string Limitations);
