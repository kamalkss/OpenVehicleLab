using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Connects a selected DTC to standardized OBD, enhanced UDS (0x22), CSV-imported, and freeze-frame
/// evidence in a DiagnosticInvestigationReport without merging ECUs or equating checklists with confirmed diagnoses.
/// </summary>
public static class GuidedInvestigationEvaluator
{
    public static GuidedInvestigationEvaluation Evaluate(
        ParsedDiagnosticTroubleCode dtc,
        DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(dtc);
        ArgumentNullException.ThrowIfNull(report);

        GuidedInvestigationTemplate template = GuidedInvestigationCatalog.ResolveTemplate(dtc);
        IReadOnlyList<DiagnosticSensorCatalogRow> catalogRows = DiagnosticSensorCatalogBuilder.Build(report);

        var candidateSignalIds = new HashSet<string>(template.PrioritySignalIds, StringComparer.Ordinal);
        foreach (DiagnosticKnowledgeEntry entry in report.DtcKnowledgeMatches)
        {
            if (string.Equals(entry.Code, dtc.BaseCode, StringComparison.OrdinalIgnoreCase))
            {
                foreach (string s in entry.RelatedSignals)
                {
                    candidateSignalIds.Add(s);
                }
            }
        }

        foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements.Where(static m => m.ServiceId == 0x22 && m.Validity == SampleValidity.Valid))
        {
            candidateSignalIds.Add(m.SignalId);
        }

        var availableMeasurements = new List<string>();
        var missingMeasurements = new List<string>();
        var evidenceRefs = new List<DiagnosticEvidenceReference>();
        if (dtc.EvidenceReference is not null)
        {
            evidenceRefs.Add(dtc.EvidenceReference);
        }

        foreach (string sigId in candidateSignalIds.OrderBy(static s => s, StringComparer.Ordinal))
        {
            DiagnosticSensorCatalogRow[] matching = catalogRows
                .Where(r => string.Equals(r.SignalId, sigId, StringComparison.Ordinal)
                    && r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded
                    && r.ObservationCount > 0)
                .ToArray();

            if (matching.Length > 0)
            {
                foreach (DiagnosticSensorCatalogRow row in matching)
                {
                    availableMeasurements.Add(
                        string.Create(CultureInfo.InvariantCulture, $"{row.DisplayName} [{row.SourceEcu} / {row.ServiceDisplay}]: {row.ValueDisplay} {row.Unit} ({row.ObservationCount} obs, latest @ {row.LatestTimestampDisplay})"));
                }
            }
            else
            {
                DiagnosticSensorCatalogRow? blockedOrUnsupported = catalogRows.FirstOrDefault(r => string.Equals(r.SignalId, sigId, StringComparison.Ordinal));
                string reason = blockedOrUnsupported is null
                    ? "Not assessed in current session"
                    : blockedOrUnsupported.AvailabilityDisplay;
                missingMeasurements.Add($"{DiagnosticSensorCatalogBuilder.FormatSignalName(sigId)} ({sigId}): {reason}");
            }
        }

        var freezeSummaries = new List<string>();
        foreach (DiagnosticFreezeFrameAssociation ff in report.FreezeFrameAssociations)
        {
            bool ecuMatches = string.Equals(ff.SourceEcu ?? string.Empty, dtc.ReportingEcu ?? string.Empty, StringComparison.OrdinalIgnoreCase);
            bool belongsToDtc = ff.TriggeringDtc is not null
                && ecuMatches
                && string.Equals(ff.TriggeringDtc.DisplayCode, dtc.DisplayCode, StringComparison.OrdinalIgnoreCase);
            if (!belongsToDtc && (ff.TriggeringDtc is not null || (!string.IsNullOrWhiteSpace(ff.SourceEcu) && !ecuMatches)))
            {
                continue;
            }

            string header = belongsToDtc
                ? $"Freeze-Frame #{ff.FrameNumber} ({ff.SourceEcu ?? "unknown ECU"}) linked to {ff.TriggeringDtc!.DisplayCode}:"
                : $"Freeze-Frame #{ff.FrameNumber} ({ff.SourceEcu ?? "unknown ECU"}) [DTC association unconfirmed]:";
            string vals = string.Join(", ", ff.Measurements.Select(m => $"{m.SignalId}={(m.Value.HasValue ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(m.Value.Value) : m.Validity.ToString())} {m.Unit}"));
            freezeSummaries.Add($"{header} {vals}");
        }

        var evaluatedHypotheses = ImmutableArray.CreateBuilder<GuidedInvestigationHypothesis>(template.Hypotheses.Length);
        foreach (GuidedInvestigationHypothesis h in template.Hypotheses)
        {
            EvaluateHypothesis(h, dtc, report, catalogRows, out GuidedInvestigationHypothesis evaluated);
            evaluatedHypotheses.Add(evaluated);
            foreach (DiagnosticEvidenceReference r in evaluated.EvidenceReferences)
            {
                if (!evidenceRefs.Contains(r))
                {
                    evidenceRefs.Add(r);
                }
            }
        }

        var refs = new List<DiagnosticSourceReference>(template.References);
        DiagnosticKnowledgeEntry? knowledge = report.DtcKnowledgeMatches
            .FirstOrDefault(k => string.Equals(k.Code, dtc.DisplayCode, StringComparison.OrdinalIgnoreCase));
        if (knowledge is not null)
        {
            foreach (DiagnosticSourceReference r in knowledge.References)
            {
                if (!refs.Any(existing => string.Equals(existing.Title, r.Title, StringComparison.Ordinal)))
                {
                    refs.Add(r);
                }
            }
        }

        string rawHex = Convert.ToHexString(dtc.RawBytes.AsSpan());
        int supportedHypCount = evaluatedHypotheses.Count(static h => h.SuggestedStatus == InvestigationHypothesisStatus.Supported);
        string conclusion = supportedHypCount > 0
            ? $"Preliminary signals align with {supportedHypCount} hypothesis/hypotheses for {dtc.DisplayCode}, but root cause remains UNCONFIRMED until required external measurements and OEM applicability checks are completed."
            : availableMeasurements.Count > 0
                ? $"Session provides {availableMeasurements.Count} relevant signal(s) for {dtc.DisplayCode}, with {missingMeasurements.Count} priority measurement(s) missing; investigation remains UNRESOLVED."
                : $"No supporting sensor measurements exist yet for {dtc.DisplayCode}; use external tests or capture targeted OBD/UDS/CSV data before drawing conclusions.";

        ImmutableArray<string> limitations =
        [
            "Supported hypothesis evidence is NOT confirmation of a failed component; never replace parts from a DTC alone.",
            "Numeric confidence scores are intentionally excluded.",
            report.VehicleProfile.IsVerified
                ? $"Vehicle applicability verified for {report.VehicleProfile.ProfileId}."
                : "Vehicle & ECU applicability remain candidate or unverified; OEM thresholds and circuit schematics are not confirmed.",
            "Unsupported or unqueried OBD/UDS parameters do not indicate component health.",
        ];

        return new GuidedInvestigationEvaluation(
            dtc.DisplayCode,
            dtc.ReportingEcu,
            rawHex,
            template.TemplateId,
            template.TemplateVersion,
            template.FamilyTitle,
            template.ReportedConditionSummary,
            evaluatedHypotheses.ToImmutable(),
            [.. availableMeasurements],
            [.. missingMeasurements],
            template.ExternalMeasurements,
            [.. freezeSummaries],
            [.. refs],
            [.. evidenceRefs],
            conclusion,
            limitations);
    }

    private static void EvaluateHypothesis(
        GuidedInvestigationHypothesis templateHypothesis,
        ParsedDiagnosticTroubleCode dtc,
        DiagnosticInvestigationReport report,
        IReadOnlyList<DiagnosticSensorCatalogRow> catalogRows,
        out GuidedInvestigationHypothesis evaluated)
    {
        var supporting = new List<string>();
        var contradicting = new List<string>();
        var missing = new List<string>();
        var refs = new List<DiagnosticEvidenceReference>();
        var seenRefs = new HashSet<DiagnosticEvidenceReference>();

        foreach (string sigId in templateHypothesis.RelevantSignals)
        {
            DiagnosticSensorCatalogRow[] available = catalogRows
                .Where(r => string.Equals(r.SignalId, sigId, StringComparison.Ordinal)
                    && r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded
                    && r.ObservationCount > 0)
                .ToArray();
            if (available.Length == 0)
            {
                missing.Add($"Signal '{sigId}' not yet measured cleanly.");
            }
            else
            {
                foreach (DiagnosticSensorCatalogRow r in available)
                {
                    supporting.Add($"Observed {r.DisplayName} [{r.SourceEcu}]: {r.ValueDisplay} {r.Unit} (count={r.ObservationCount}).");
                }
            }
        }

        // Cross-link calculated rule findings that touch relevant signals or matching DTC ECU.
        foreach (DiagnosticAnomalyFinding finding in report.CalculatedFindings)
        {
            bool ecuMatches = string.IsNullOrWhiteSpace(dtc.ReportingEcu)
                || finding.EvidenceReferences.Any(er => string.IsNullOrWhiteSpace(er.SourceEcu) || string.Equals(er.SourceEcu, dtc.ReportingEcu, StringComparison.OrdinalIgnoreCase));
            bool signalOverlap = templateHypothesis.RelevantSignals.Any(sig =>
                finding.Summary.Contains(sig, StringComparison.OrdinalIgnoreCase)
                || finding.SupportingEvidence.Any(e => e.Contains(sig, StringComparison.OrdinalIgnoreCase)));

            if (ecuMatches && signalOverlap)
            {
                supporting.Add($"Rule finding ({finding.RuleId}): {finding.Summary}");
                foreach (DiagnosticEvidenceReference er in finding.EvidenceReferences)
                {
                    if (seenRefs.Add(er))
                    {
                        refs.Add(er);
                    }
                }
            }
        }

        // Voltage check for electrical/misfire hypotheses: report steady normal voltage as slight contradiction if >13.2V while low-voltage hypothesis active.
        if (string.Equals(templateHypothesis.HypothesisId, "elec.low_supply", StringComparison.Ordinal))
        {
            DecodedDiagnosticMeasurement[] volts = report.DecodedMeasurements
                .Where(m => m.SignalId == "obd.control_module_voltage" && m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true })
                .ToArray();
            if (volts.Length > 0)
            {
                double minV = volts.Min(static v => DiagnosticSensorCatalogBuilder.ToDouble(v.Value!.Value));
                if (minV < 11.8)
                {
                    supporting.Add(string.Create(CultureInfo.InvariantCulture, $"Observed Control Module Voltage dip to {minV:0.00} V (< 11.8 V threshold)."));
                }
                else
                {
                    contradicting.Add(string.Create(CultureInfo.InvariantCulture, $"Observed Control Module Voltage remained >= {minV:0.00} V (no low-voltage dip captured, though loaded drop test is still required)."));
                }
            }
        }

        InvestigationHypothesisStatus suggestedStatus = InvestigationHypothesisStatus.NotAssessed;
        if (contradicting.Count > 0 && supporting.Count == 0)
        {
            suggestedStatus = InvestigationHypothesisStatus.Contradicted;
        }
        else if (supporting.Any(static s => s.StartsWith("Rule finding", StringComparison.Ordinal) || s.Contains("dip to", StringComparison.Ordinal)))
        {
            suggestedStatus = InvestigationHypothesisStatus.Supported;
        }
        else if (supporting.Count > 0 || missing.Count > 0)
        {
            suggestedStatus = supporting.Count > 0
                ? InvestigationHypothesisStatus.Unresolved
                : InvestigationHypothesisStatus.NotAssessed;
        }

        evaluated = templateHypothesis with
        {
            SuggestedStatus = suggestedStatus,
            ObservedSupportingEvidence = [.. supporting],
            ObservedContradictingEvidence = [.. contradicting],
            MissingEvidence = [.. missing],
            EvidenceReferences = [.. refs],
        };
    }
}
