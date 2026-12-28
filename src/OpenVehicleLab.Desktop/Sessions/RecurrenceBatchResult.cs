using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Aggregated outcome of cross-session fault recurrence analysis across workspace-qualified sessions,
/// preserving every skipped/unavailable session warning rather than overwriting prior failures.
/// </summary>
public sealed record RecurrenceBatchResult(
    ImmutableArray<FaultRecurrenceSummary> Summaries,
    ImmutableArray<SessionReference> AnalyzedSessions,
    ImmutableArray<string> SkippedWarnings,
    int TotalDistinctSessionCount,
    int LoadedSessionCount)
{
    public bool HasWarnings => !SkippedWarnings.IsDefaultOrEmpty && SkippedWarnings.Length > 0;
}
