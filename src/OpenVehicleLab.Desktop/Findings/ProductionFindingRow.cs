using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>One finding of a production rule, ready to show. It never names a part as the confirmed cause.</summary>
/// <param name="EvidenceAppendIndices">Records of the open recording that can be opened in the Evidence tab.</param>
/// <param name="EvidenceNote">How many readings were used, and how many of them cannot be opened here.</param>
public sealed record ProductionFindingRow(
    string RuleId,
    string RuleVersion,
    string Confidence,
    string Title,
    string SourceEcu,
    string Threshold,
    string ThresholdSource,
    string Summary,
    ImmutableArray<string> CompetingHypotheses,
    ImmutableArray<string> NextChecks,
    string Limitations,
    ImmutableArray<long> EvidenceAppendIndices,
    string EvidenceNote)
{
    public static ProductionFindingRow From(ProductionDiagnosticFinding finding, string? sessionId)
    {
        ArgumentNullException.ThrowIfNull(finding);
        ImmutableArray<long> here = EvidenceLinks.InSession(finding.EvidenceReferences, sessionId);
        int earlier = finding.EvidenceReferences.Count(r => r.IsPersisted && r.SessionId != sessionId);
        string note = string.Create(CultureInfo.InvariantCulture, $"{here.Length} saved record{(here.Length == 1 ? string.Empty : "s")} of this recording")
            + (earlier == 0 ? "." : string.Create(CultureInfo.InvariantCulture, $", and {earlier} reading{(earlier == 1 ? string.Empty : "s")} of an earlier recording."));
        return new ProductionFindingRow(
            finding.RuleId,
            finding.RuleVersion,
            finding.Confidence.ToString(),
            finding.Title,
            finding.SourceEcu,
            finding.ThresholdUsed ?? "No limit used",
            finding.ThresholdSource ?? "-",
            finding.Summary,
            finding.CompetingHypotheses,
            finding.NextCheapestChecks,
            finding.Limitations,
            here,
            note);
    }
}
