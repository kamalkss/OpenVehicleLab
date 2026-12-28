using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop;

/// <summary>Formats coherent DTC fault investigations and resolves related signal status without claiming root cause.</summary>
public static class FaultInvestigationFormatter
{
    public static string FormatDetails(FaultCodeRow row, DiagnosticInvestigationReport report)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(report);

        ParsedDiagnosticTroubleCode dtc = row.Code;
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"Reporting ECU      : {row.SourceEcu}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Namespace/Service  : {row.NamespaceLabel} / Service {row.ServiceLabel}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Code Format / Spec : {dtc.CodeFormat} | Raw={Convert.ToHexString(dtc.RawBytes.AsSpan())}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Status Summary     : {row.StatusLabel}");
        if (dtc.ProtocolStatusByte.HasValue || dtc.StatusAvailabilityMask.HasValue)
        {
            string statusHex = dtc.ProtocolStatusByte.HasValue ? $"0x{dtc.ProtocolStatusByte.Value:X2}" : "-";
            string maskHex = dtc.StatusAvailabilityMask.HasValue ? $"0x{dtc.StatusAvailabilityMask.Value:X2}" : "-";
            string ftbHex = dtc.FailureTypeByte.HasValue ? $"0x{dtc.FailureTypeByte.Value:X2}" : "-";
            sb.AppendLine(CultureInfo.InvariantCulture, $"Protocol Status    : status={statusHex} | statusAvailabilityMask={maskHex} | byte3/FTB={ftbHex}");
        }

        if (!string.IsNullOrWhiteSpace(dtc.UnsupportedStatusBitsNote))
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Status Bit Warning : {dtc.UnsupportedStatusBitsNote}");
        }

        sb.AppendLine(CultureInfo.InvariantCulture, $"Raw Response Hex   : {dtc.SourceResponseHex}");
        sb.AppendLine(CultureInfo.InvariantCulture, $"Root-Cause Status  : Unconfirmed (DTC records a monitored symptom/threshold trigger, not proof of part failure)");

        if (dtc.EvidenceReference is { AppendIndex: not null } or { SessionId: not null })
        {
            DiagnosticEvidenceReference evRef = dtc.EvidenceReference!;
            string appendStr = evRef.AppendIndex?.ToString(CultureInfo.InvariantCulture) ?? "-";
            string segStr = evRef.ClockSegmentId?.ToString(CultureInfo.InvariantCulture) ?? "-";
            string tickStr = evRef.TimestampTicks?.ToString(CultureInfo.InvariantCulture) ?? "-";
            string seqStr = evRef.SourceSequence?.ToString(CultureInfo.InvariantCulture) ?? "-";
            sb.AppendLine(CultureInfo.InvariantCulture, $"Original Evidence  : append_index={appendStr}, clock_seg={segStr}, ticks={tickStr}, seq={seqStr}");
        }
        else if (row.ImportedContext is ImportedDtcContext ctx)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Evidence Origin    : Imported scan-tool / pasted report (NOT ECU-verified raw bytes; Source={ctx.ScanToolSource ?? "unspecified"})");
            if (!string.IsNullOrWhiteSpace(ctx.Description))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Reported Desc.     : {ctx.Description}");
            }

            if (!string.IsNullOrWhiteSpace(ctx.FreezeFrameNote))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Freeze-Frame Note  : {ctx.FreezeFrameNote}");
            }

            if (!string.IsNullOrWhiteSpace(ctx.UserNotes))
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"User Notes         : {ctx.UserNotes}");
            }
        }
        else if (dtc.EvidenceReference?.IsManualInput == true)
        {
            sb.AppendLine("Evidence Origin    : Manual user entry (not an ECU-recorded observation)");
        }

        sb.AppendLine();
        if (row.Knowledge is DiagnosticKnowledgeEntry k)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Code Definition ({k.KnowledgeVersion} — {k.ReviewStatus}):");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  {k.Summary}");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Vehicle Scope & Limits: {k.ApplicableScope}");
            sb.AppendLine();
            AppendBullets(sb, "Potential Causes (Hypotheses Only — Verify Before Replacing Parts):", k.PotentialCauses);
            AppendBullets(sb, "Related Physical Components:", k.RelatedComponents);
            AppendBullets(sb, "Supporting Observations to Check:", k.SupportingObservations);
            AppendBullets(sb, "Contradictory / Alternative Explanations:", k.ContradictoryObservations);
            AppendBullets(sb, "Suggested Further Investigation:", k.RecommendedInvestigations);
            AppendBullets(sb, "Missing Evidence Before Acting:", k.MissingEvidence);
            AppendBullets(sb, "Safety Implications:", k.SafetyImplications);
            sb.AppendLine("Technical Source References:");
            foreach (DiagnosticSourceReference src in k.References)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - [{src.ClaimType}] {src.Publisher}: {src.Title} ({src.RevisionDate}) — {src.DocumentOrUrl}");
            }
        }
        else
        {
            sb.AppendLine("Local Knowledge Status:");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  No verified local definition exists for {dtc.DisplayCode}.");
            sb.AppendLine("  Manufacturer-specific (e.g. P1xxx) and unknown codes remain unmapped rather than guessed.");
            sb.AppendLine("  Inspect related recorded signals below and use the Research tab with official OEM repair manuals.");
        }

        if (row.FreezeFrame is DiagnosticFreezeFrameAssociation ff)
        {
            sb.AppendLine();
            string ffAppend = ff.FreezeDtcEvidenceReference?.AppendIndex?.ToString(CultureInfo.InvariantCulture) ?? "unrecorded";
            sb.AppendLine(CultureInfo.InvariantCulture, $"Associated Freeze-Frame #{ff.FrameNumber} (ECU: {ff.SourceEcu}, TriggeringDTC={ff.TriggeringDtc?.DisplayCode ?? "unconfirmed"}, FreezeDTC append_index={ffAppend}):");
            foreach (DecodedDiagnosticMeasurement m in ff.Measurements)
            {
                string val = m.Validity == SampleValidity.Valid && m.Value is { IsInitialized: true } fp
                    ? DiagnosticSensorCatalogBuilder.FormatFixedPoint(fp)
                    : $"({m.Validity})";
                sb.AppendLine(CultureInfo.InvariantCulture, $"  - {m.SignalId} (PID 0x{m.ParameterId:X2}): {val} {m.Unit}");
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.InvariantCulture, $"Associated Freeze-Frame: Unavailable / Incomplete — no Service 02 PID 0x02 association established for ECU '{row.SourceEcu}' and code {row.DisplayCode}.");
        }

        string[] incompleteFfNotes = report.MalformedResponses
            .Concat(report.MissingInformation)
            .Where(static s =>
                s.Contains("0x02", StringComparison.OrdinalIgnoreCase)
                || s.Contains("freeze", StringComparison.OrdinalIgnoreCase)
                || s.Contains("Timeout", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal)
            .Take(4)
            .ToArray();
        if (incompleteFfNotes.Length > 0)
        {
            sb.AppendLine();
            AppendBullets(sb, "Incomplete / Malformed Freeze-Frame Evidence:", incompleteFfNotes);
        }

        if (report.MissingInformation.Length > 0)
        {
            sb.AppendLine();
            AppendBullets(sb, "Session / Profile Missing Evidence:", report.MissingInformation.Take(4));
        }

        return sb.ToString();
    }

    public static IReadOnlyList<RelatedSignalRow> BuildRelatedSignals(
        FaultCodeRow? row,
        IReadOnlyList<DiagnosticSensorCatalogRow> sensorRows)
    {
        if (row is null)
        {
            return [];
        }

        var targetIds = new HashSet<string>(StringComparer.Ordinal);
        if (row.Knowledge is not null)
        {
            foreach (string s in row.Knowledge.RelatedSignals)
            {
                targetIds.Add(s);
            }
        }

        if (row.FreezeFrame is not null)
        {
            foreach (DecodedDiagnosticMeasurement m in row.FreezeFrame.Measurements)
            {
                targetIds.Add(m.SignalId);
            }
        }

        GuidedInvestigationTemplate guideTemplate = GuidedInvestigationCatalog.ResolveTemplate(row.Code);
        foreach (string s in guideTemplate.PrioritySignalIds)
        {
            targetIds.Add(s);
        }

        foreach (DiagnosticSensorCatalogRow enhanced in sensorRows.Where(static r => r.ServiceId == 0x22 && !r.SignalId.StartsWith("ext.", StringComparison.Ordinal)))
        {
            targetIds.Add(enhanced.SignalId);
        }

        if (targetIds.Count == 0)
        {
            return sensorRows
                .Where(static s => s.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded)
                .Take(6)
                .Select(static s => new RelatedSignalRow(s.SignalId, s.DisplayName, s.SourceEcu, s.ValueDisplay, s.Unit, s.AvailabilityDisplay, s.LatestAppendIndex))
                .ToList();
        }

        var result = new List<RelatedSignalRow>();
        foreach (string sigId in targetIds)
        {
            List<DiagnosticSensorCatalogRow> matches = sensorRows
                .Where(s => string.Equals(s.SignalId, sigId, StringComparison.Ordinal))
                .ToList();
            if (matches.Count == 0)
            {
                result.Add(new RelatedSignalRow(
                    sigId,
                    DiagnosticSensorCatalogBuilder.FormatSignalName(sigId),
                    "(not in session)",
                    "(not observed)",
                    "-",
                    "Missing / Unknown",
                    null));
                continue;
            }

            foreach (DiagnosticSensorCatalogRow match in matches)
            {
                result.Add(new RelatedSignalRow(
                    match.SignalId,
                    match.DisplayName,
                    match.SourceEcu,
                    match.ValueDisplay,
                    match.Unit,
                    match.AvailabilityDisplay,
                    match.LatestAppendIndex));
            }
        }

        return result;
    }

    private static void AppendBullets(StringBuilder sb, string heading, IEnumerable<string> items)
    {
        string[] array = items.ToArray();
        if (array.Length == 0)
        {
            return;
        }

        sb.AppendLine(heading);
        foreach (string item in array)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  - {item}");
        }

        sb.AppendLine();
    }
}
