using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Tracks recurrence of one fault identity (DisplayCode, Namespace, ReportingEcu) across locally associated sessions.
/// Never conflates unrelated ECUs, infers true ECU first occurrence, or treats incomplete-scan absence as repair success.
/// </summary>
public sealed record FaultRecurrenceSummary(
    string DisplayCode,
    DtcNamespace Namespace,
    string ReportingEcu,
    int OccurrenceCount,
    int TotalSessionsEvaluated,
    string LatestObservedStatus,
    string FirstLocallyObservedUtc,
    string LastLocallyObservedUtc,
    ImmutableArray<string> ObservedInSessionIds,
    bool PresentInLatestSession,
    string ProgressionAssessment,
    string FreezeFrameSummary,
    string LinkedMaintenanceOrRepair);
