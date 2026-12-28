using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Analyzes fault recurrence strictly by (DisplayCode, Namespace, ReportingEcu) across chronological vehicle sessions.
/// </summary>
public static class FaultRecurrenceAnalyzer
{
    public static ImmutableArray<FaultRecurrenceSummary> Analyze(
        IReadOnlyList<(DiagnosticInvestigationReport Report, string? ObservedTimestampUtc, bool IsCompleteSession)> chronologicalSessions,
        IReadOnlyList<VehicleHistoryEntry> historyEntries)
    {
        ArgumentNullException.ThrowIfNull(chronologicalSessions);
        ArgumentNullException.ThrowIfNull(historyEntries);

        if (chronologicalSessions.Count == 0)
        {
            return [];
        }

        var groups = new Dictionary<(string Code, DtcNamespace Ns, string Ecu), List<(int SessionIndex, string SessionId, string ObservedUtc, ParsedDiagnosticTroubleCode Dtc, DiagnosticInvestigationReport Report)>>();

        for (int idx = 0; idx < chronologicalSessions.Count; idx++)
        {
            (DiagnosticInvestigationReport report, string? tsUtc, _) = chronologicalSessions[idx];
            string sessId = report.SessionId ?? string.Create(CultureInfo.InvariantCulture, $"session-{idx + 1}");
            string effectiveUtc = string.IsNullOrWhiteSpace(tsUtc) ? "(unknown local timestamp)" : tsUtc.Trim();

            foreach (ParsedDiagnosticTroubleCode dtc in report.ReportedDtcs)
            {
                string ecu = string.IsNullOrWhiteSpace(dtc.ReportingEcu) ? "(unknown ECU — unmerged)" : dtc.ReportingEcu.Trim();
                var key = (dtc.DisplayCode.ToUpperInvariant(), dtc.Namespace, ecu);
                if (!groups.TryGetValue(key, out List<(int, string, string, ParsedDiagnosticTroubleCode, DiagnosticInvestigationReport)>? list))
                {
                    list = [];
                    groups[key] = list;
                }

                list.Add((idx, sessId, effectiveUtc, dtc, report));
            }
        }

        (DiagnosticInvestigationReport latestReport, _, bool latestIsComplete) = chronologicalSessions[^1];
        string latestSessionId = latestReport.SessionId ?? string.Create(CultureInfo.InvariantCulture, $"session-{chronologicalSessions.Count}");
        var maintenanceEntries = historyEntries
            .Where(static e => e.EntryKind is VehicleHistoryEntryKind.RepairEvent or VehicleHistoryEntryKind.MaintenanceEvent)
            .ToArray();

        var results = ImmutableArray.CreateBuilder<FaultRecurrenceSummary>(groups.Count);
        foreach (var kv in groups.OrderBy(static g => g.Key.Code, StringComparer.Ordinal).ThenBy(static g => g.Key.Ecu, StringComparer.Ordinal))
        {
            var hits = kv.Value;
            var first = hits[0];
            var last = hits[^1];
            int distinctSessionCount = hits.Select(static h => h.SessionIndex).Distinct().Count();
            string[] distinctSessions = hits.Select(static h => h.SessionId).Distinct(StringComparer.Ordinal).ToArray();
            bool inLatest = hits.Any(h => h.SessionIndex == chronologicalSessions.Count - 1);

            string progression = AssessProgression(inLatest, distinctSessionCount, chronologicalSessions.Count, latestReport, latestIsComplete, kv.Key.Ecu, latestSessionId);

            var ffNotes = new List<string>();
            foreach (var h in hits)
            {
                foreach (DiagnosticFreezeFrameAssociation ff in h.Report.FreezeFrameAssociations)
                {
                    if (ff.TriggeringDtc is not null
                        && string.Equals(ff.TriggeringDtc.DisplayCode, kv.Key.Code, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(ff.SourceEcu ?? "(unknown ECU — unmerged)", kv.Key.Ecu, StringComparison.OrdinalIgnoreCase))
                    {
                        ffNotes.Add($"{h.SessionId}:FF#{ff.FrameNumber}({ff.Measurements.Length} PID)");
                    }
                }
            }

            string ffSummary = ffNotes.Count > 0 ? string.Join("; ", ffNotes) : "-";

            string[] relatedRepairs = maintenanceEntries
                .Where(m => m.AssociatedDtcs.IsDefaultOrEmpty || m.AssociatedDtcs.Any(c => string.Equals(c, kv.Key.Code, StringComparison.OrdinalIgnoreCase)))
                .Select(m => $"{m.UserEventDate ?? m.CreatedUtc}: {m.Title} ({m.EntryKind})")
                .ToArray();
            string repairSummary = relatedRepairs.Length > 0 ? string.Join("; ", relatedRepairs) : "-";

            results.Add(new FaultRecurrenceSummary(
                kv.Key.Code,
                kv.Key.Ns,
                kv.Key.Ecu,
                distinctSessionCount,
                chronologicalSessions.Count,
                last.Dtc.StatusCategory.ToString(),
                first.ObservedUtc,
                last.ObservedUtc,
                [.. distinctSessions],
                inLatest,
                progression,
                ffSummary,
                repairSummary));
        }

        return results.ToImmutable();
    }

    private static string AssessProgression(
        bool inLatest,
        int hitCount,
        int totalSessions,
        DiagnosticInvestigationReport latestReport,
        bool latestIsComplete,
        string ecuKey,
        string latestSessionId)
    {
        if (inLatest)
        {
            return hitCount > 1
                ? $"Persistent / Recurring across {hitCount} of {totalSessions} local sessions (present in latest '{latestSessionId}'). Note: local first observation is not necessarily the ECU's original occurrence."
                : $"Present in latest session '{latestSessionId}' (single local session only).";
        }

        bool codeReadDamaged = latestReport.Answers is { } answers
            && ShareSafeSummary.FaultReads.Any(read => answers.Of(read.Service).HasFlag(ReadAnswer.Damaged));
        bool scannedDtcServiceCleanly = !latestReport.IsPartialAnalysis
            && !codeReadDamaged
            && latestIsComplete
            && latestReport.ObservedRawResponses.Any(r =>
                (r.ServiceId is 0x03 or 0x07 or 0x0A or 0x19)
                && string.Equals(r.SourceEcu ?? "(unknown ECU — unmerged)", ecuKey, StringComparison.OrdinalIgnoreCase))
            && !latestReport.QueryOutcomes.Any(static o =>
                o is DiagnosticQueryOutcome.NoResponse or DiagnosticQueryOutcome.Timeout or DiagnosticQueryOutcome.MalformedResponse or DiagnosticQueryOutcome.NegativeResponse);

        return scannedDtcServiceCleanly
            ? $"Not reported in latest complete DTC scan '{latestSessionId}' for ECU '{ecuKey}' (possible improvement, not guaranteed repaired if fault monitor criteria have not completed)."
            : $"Absent from '{latestSessionId}', but later session is incomplete, lacked a verified clean DTC scan for ECU '{ecuKey}', or had query errors (INCONCLUSIVE — do not claim repair succeeded).";
    }
}
