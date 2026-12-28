using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Loads and evaluates vehicle history sessions for cross-session fault recurrence,
/// deduplicating strictly by <c>(NormalizedWorkspaceRoot, SessionId)</c> and collecting
/// all skipped/unavailable session warnings into <see cref="RecurrenceBatchResult.SkippedWarnings"/>.
/// </summary>
public static class RecurrenceBatchRunner
{
    public static async Task<RecurrenceBatchResult> RunAsync(
        IReadOnlyList<VehicleHistoryEntry> historyEntries,
        VehicleApplicabilityProfile vehicleProfile,
        VehicleDefinitionPack? vehicleDefinition = null,
        LoadedDiagnosticSession? fallbackCurrentSession = null,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>>? openSessionAsync = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(historyEntries);
        ArgumentNullException.ThrowIfNull(vehicleProfile);

        var warnings = ImmutableArray.CreateBuilder<string>();
        var analyzedRefs = ImmutableArray.CreateBuilder<SessionReference>();
        var loadedList = new List<(DiagnosticInvestigationReport Report, string? ObservedUtc, bool IsComplete)>();
        var seenSessions = new HashSet<SessionReference>(SessionReference.IdentityComparer);

        var orderedEntries = historyEntries
            .Where(static x => !string.IsNullOrWhiteSpace(x.SessionId))
            .OrderBy(static x => x.RecordedTimestampUtc ?? x.CreatedUtc, StringComparer.Ordinal)
            .ToList();

        foreach (VehicleHistoryEntry entry in orderedEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(entry.WorkspaceRoot))
            {
                warnings.Add(
                    $"Skipped legacy history entry '{entry.EntryId}' for session '{entry.SessionId}': WorkspaceRoot is missing.");
                continue;
            }

            if (!SessionReference.IsValidSessionId(entry.SessionId))
            {
                warnings.Add(
                    $"Skipped history entry '{entry.EntryId}' in workspace '{entry.WorkspaceRoot}': invalid session ID '{entry.SessionId}'.");
                continue;
            }

            var reference = new SessionReference(
                entry.WorkspaceRoot,
                entry.SessionId!,
                entry.EvidenceDigest,
                entry.Title);

            if (!seenSessions.Add(reference))
            {
                continue;
            }

            try
            {
                LoadedDiagnosticSession loaded;
                if (openSessionAsync is not null)
                {
                    loaded = await openSessionAsync(reference, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    SessionResolutionResult resolution = SessionWorkspaceResolver.Resolve(reference);
                    if (!resolution.IsResolved || resolution.ResolvedReference is null)
                    {
                        warnings.Add(
                            $"Skipped unavailable session '{reference.SessionId}' in workspace '{reference.WorkspaceRoot}' ({resolution.Kind}): {resolution.DiagnosticMessage}");
                        continue;
                    }

                    loaded = await DesktopSessionService
                        .OpenSessionReadOnlyAsync(
                            resolution.ResolvedReference.WorkspaceRoot!,
                            resolution.ResolvedReference.SessionId,
                            vehicleProfile,
                            manualDtcs: null,
                            vehicleDefinition,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                loadedList.Add((
                    loaded.Report,
                    entry.RecordedTimestampUtc ?? entry.CreatedUtc,
                    loaded.Snapshot?.Completeness == CompletenessStatus.Complete));
                analyzedRefs.Add(reference with
                {
                    EvidenceDigest = loaded.Report.EvidenceDigest ?? reference.EvidenceDigest,
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && ex is not OperationCanceledException)
            {
                warnings.Add(
                    $"Skipped unavailable session '{reference.SessionId}' in workspace '{reference.WorkspaceRoot}': {ex.Message}");
            }
        }

        if (seenSessions.Count == 0 && loadedList.Count == 0 && fallbackCurrentSession is not null)
        {
            loadedList.Add((
                fallbackCurrentSession.Report,
                fallbackCurrentSession.Snapshot?.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
                fallbackCurrentSession.Snapshot?.Completeness == CompletenessStatus.Complete));
            analyzedRefs.Add(SessionReference.FromLoadedSession(fallbackCurrentSession));
        }

        ImmutableArray<FaultRecurrenceSummary> summaries = FaultRecurrenceAnalyzer.Analyze(loadedList, historyEntries);
        return new RecurrenceBatchResult(
            summaries,
            analyzedRefs.ToImmutable(),
            warnings.ToImmutable(),
            TotalDistinctSessionCount: seenSessions.Count > 0 ? seenSessions.Count : loadedList.Count,
            LoadedSessionCount: loadedList.Count);
    }
}
