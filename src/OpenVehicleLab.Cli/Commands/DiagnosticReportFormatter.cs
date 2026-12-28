using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Cli.Commands;

internal static class DiagnosticReportFormatter
{
    public static void Write(TextWriter output, DiagnosticInvestigationReport report, string? caseLabel = null)
    {
        output.WriteLine("OpenVehicleLab — Offline Diagnostic Investigation");
        if (!string.IsNullOrWhiteSpace(caseLabel))
        {
            output.WriteLine($"Fixture case: {caseLabel}");
        }

        if (!string.IsNullOrWhiteSpace(report.SessionId))
        {
            output.WriteLine($"Session: {report.SessionId}");
        }

        if (!string.IsNullOrWhiteSpace(report.EvidenceDigest))
        {
            output.WriteLine($"Evidence digest: {report.EvidenceDigest}");
        }

        output.WriteLine($"Vehicle profile: {report.VehicleProfile.ProfileId} (verified={report.VehicleProfile.IsVerified})");
        output.WriteLine($"Observed raw responses: {report.ObservedRawResponses.Length.ToString(CultureInfo.InvariantCulture)}");

        if (!report.CapabilitySummaries.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("Discovered ECU Capabilities:");
            foreach (ObdCapabilitySummary cap in report.CapabilitySummaries)
            {
                string ranges = string.Join(", ", cap.DiscoveredBitmapRanges.Select(static r => $"0x{r:X2}"));
                string undecoded = cap.SupportedUndecodedParameters.Length == 0
                    ? "none"
                    : string.Join(", ", cap.SupportedUndecodedParameters.Select(static p => $"0x{p:X2}"));
                output.WriteLine($"  - ECU={cap.SourceEcu} svc=0x{cap.ServiceId:X2} status={cap.DiscoveryStatus} ranges=[{ranges}] supportedCount={cap.SupportedParameters.Length} undecoded=[{undecoded}]");
            }
        }

        if (!report.CapabilityConflicts.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("Capability Conflicts:");
            foreach (ObdCapabilityConflict conflict in report.CapabilityConflicts)
            {
                output.WriteLine($"  - {conflict.Description}");
            }
        }

        output.WriteLine();
        output.WriteLine("Reported / Entered DTCs:");
        if (report.ReportedDtcs.Length == 0)
        {
            output.WriteLine("  (none)");
        }
        else
        {
            foreach (ParsedDiagnosticTroubleCode dtc in report.ReportedDtcs)
            {
                string rawHex = Convert.ToHexString(dtc.RawBytes.AsSpan());
                string refText = FormatEvidenceReference(dtc.EvidenceReference);
                output.WriteLine($"  - {dtc.DisplayCode} [{dtc.Namespace}, {dtc.StatusCategory}] ecu={dtc.ReportingEcu ?? "(manual)"} raw={rawHex} {refText}");
            }
        }

        if (!report.FreezeFrameAssociations.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("Freeze-Frame Snapshots:");
            foreach (DiagnosticFreezeFrameAssociation ff in report.FreezeFrameAssociations)
            {
                string trigger = ff.TriggeringDtc is not null ? ff.TriggeringDtc.DisplayCode : "(unassociated: no PID 02 FreezeDTC observed)";
                output.WriteLine($"  - ECU={ff.SourceEcu ?? "(unknown)"} frame={ff.FrameNumber} triggeringDtc={trigger} measurements={ff.Measurements.Length}");
            }
        }

        if (!report.MonitorStatuses.IsDefaultOrEmpty || !report.MonitorTestResults.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("OBD Readiness & Monitor Results:");
            foreach (ObdMonitorStatus st in report.MonitorStatuses)
            {
                output.WriteLine($"  - Service 01 PID 01 (ECU={st.SourceEcu ?? "(unknown)"}): MIL={st.MilOn}, confirmedDtcs={st.ConfirmedDtcCount}, raw={Convert.ToHexString(st.RawStatusBytes.AsSpan())}");
            }

            foreach (ObdMonitorTestResult mtr in report.MonitorTestResults)
            {
                output.WriteLine($"  - Service 06 (ECU={mtr.SourceEcu ?? "(unknown)"}): MID=0x{mtr.MonitorId:X2} TID=0x{mtr.TestId:X2} UASID=0x{mtr.UnitAndScalingId:X2} rawVal={mtr.RawTestValue} rawMin={mtr.RawMinLimit} rawMax={mtr.RawMaxLimit} => {ObdSelfTestText.Describe(mtr)}");
            }
        }

        output.WriteLine();
        output.WriteLine("Knowledge Source Statements:");
        foreach (var code in report.ReportedDtcs.Select(static c => (c.DisplayCode, c.Namespace)).Distinct())
        {
            output.WriteLine($"  {code.DisplayCode}: {CarKnowledge.For(report.VehicleProfile).Explain(code.DisplayCode, code.Namespace).Title}");
        }

        if (report.DtcKnowledgeMatches.Length == 0)
        {
            output.WriteLine("  (no verified local knowledge matches)");
        }
        else
        {
            foreach (DiagnosticKnowledgeEntry entry in report.DtcKnowledgeMatches)
            {
                output.WriteLine($"  - {entry.Code}: {entry.Title} ({entry.KnowledgeVersion}, {entry.ReviewStatus})");
                output.WriteLine($"    Summary: {entry.Summary}");
                output.WriteLine($"    Scope: {entry.ApplicableScope}");
                output.WriteLine($"    Potential causes: {string.Join("; ", entry.PotentialCauses)}");
                output.WriteLine($"    Related signals: {string.Join(", ", entry.RelatedSignals)}");
                foreach (DiagnosticSourceReference cite in entry.References)
                {
                    output.WriteLine($"    Citation [{cite.ClaimType}]: {cite.Publisher} — {cite.Title} ({cite.DocumentOrUrl}, {cite.RevisionDate})");
                }
            }
        }

        output.WriteLine();
        output.WriteLine("Decoded Sensor / ECU Measurements:");
        if (report.DecodedMeasurements.Length == 0)
        {
            output.WriteLine("  (none)");
        }
        else
        {
            foreach (DecodedDiagnosticMeasurement m in report.DecodedMeasurements)
            {
                string valueText = m.Value.HasValue
                    ? FormatFixedPoint(m.Value.Value) + (m.Unit is null ? string.Empty : $" {m.Unit}")
                    : "(absent)";
                string frameText = m.FrameNumber.HasValue ? $" frame={m.FrameNumber.Value}" : string.Empty;
                string refText = FormatEvidenceReference(m.EvidenceReference);
                output.WriteLine($"  - {m.SignalId} ({m.EntityKind}){frameText}: {valueText} [outcome={m.QueryOutcome}, availability={m.Availability}, validity={m.Validity}, ecu={m.SourceEcu ?? "(unknown)"}] {refText}");
                if (!string.IsNullOrWhiteSpace(m.FailureReason))
                {
                    output.WriteLine($"    Detail: {m.FailureReason}");
                }
            }
        }

        if (report.MalformedResponses.Length > 0)
        {
            output.WriteLine();
            output.WriteLine("Malformed / Mismatched Inputs:");
            foreach (string bad in report.MalformedResponses)
            {
                output.WriteLine($"  - {bad}");
            }
        }

        output.WriteLine();
        output.WriteLine("Independently Calculated Findings:");
        if (report.CalculatedFindings.Length == 0)
        {
            output.WriteLine("  (none)");
        }
        else
        {
            foreach (DiagnosticAnomalyFinding finding in report.CalculatedFindings)
            {
                output.WriteLine($"  - [{finding.RuleId}@{finding.RuleVersion}; synthetic_demo={finding.IsSyntheticDemonstration}] {finding.Title}");
                output.WriteLine($"    Summary: {finding.Summary}");
                output.WriteLine($"    Supporting: {string.Join("; ", finding.SupportingEvidence)}");
                output.WriteLine($"    Alternatives: {string.Join("; ", finding.ContradictoryOrAlternativeExplanations)}");
                if (!finding.EvidenceReferences.IsDefaultOrEmpty)
                {
                    output.WriteLine($"    Evidence refs: {string.Join(", ", finding.EvidenceReferences.Select(FormatEvidenceReference))}");
                }

                output.WriteLine($"    Limitations: {finding.Limitations}");
            }
        }

        if (!report.RuleAssessmentNotes.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("Rule Context / Inconclusive Notes:");
            foreach (string note in report.RuleAssessmentNotes)
            {
                output.WriteLine($"  - {note}");
            }
        }

        if (!report.ResearchPlans.IsDefaultOrEmpty)
        {
            output.WriteLine();
            output.WriteLine("Offline Research Plans:");
            foreach (DiagnosticResearchPlan plan in report.ResearchPlans)
            {
                output.WriteLine($"  - Query: {plan.ResearchQuery} [{plan.ReviewStatus}]");
            }
        }

        output.WriteLine();
        output.WriteLine("Missing Information:");
        foreach (string missing in report.MissingInformation)
        {
            output.WriteLine($"  - {missing}");
        }

        output.WriteLine();
        output.WriteLine("Further Investigation:");
        if (report.FurtherInvestigation.Length == 0)
        {
            output.WriteLine("  - Capture additional corroborating measurements or inspect relevant physical circuits.");
        }
        else
        {
            foreach (string next in report.FurtherInvestigation)
            {
                output.WriteLine($"  - {next}");
            }
        }

        output.WriteLine();
        output.WriteLine("Explicit Limitations:");
        foreach (string limit in report.ExplicitLimitations)
        {
            output.WriteLine($"  - {limit}");
        }

        output.WriteLine("Physical hardware access: None");
    }

    private static string FormatEvidenceReference(DiagnosticEvidenceReference? reference)
    {
        if (reference is null)
        {
            return "ref=(unpersisted)";
        }

        if (reference.IsManualInput)
        {
            return $"ref=(manual raw={reference.RawHex})";
        }

        return reference.IsPersisted
            ? $"ref=(session={reference.SessionId}, append={reference.AppendIndex}, seg={reference.ClockSegmentId}, ticks={reference.TimestampTicks}, seq={reference.SourceSequence})"
            : $"ref=(fixture raw={reference.RawHex})";
    }

    private static string FormatFixedPoint(FixedPointValue value)
    {
        if (value.ScaleExponent == 0)
        {
            return value.Mantissa.ToString(CultureInfo.InvariantCulture);
        }

        decimal factor = 1m;
        if (value.ScaleExponent < 0)
        {
            for (int i = 0; i < -value.ScaleExponent; i++)
            {
                factor /= 10m;
            }
        }
        else
        {
            for (int i = 0; i < value.ScaleExponent; i++)
            {
                factor *= 10m;
            }
        }

        return (value.Mantissa * factor).ToString(CultureInfo.InvariantCulture);
    }
}
