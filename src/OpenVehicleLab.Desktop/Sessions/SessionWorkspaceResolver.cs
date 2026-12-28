using System.Collections.Immutable;
using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Resolves session references, history entries, and workspace selectors strictly to an exact
/// <c>(NormalizedWorkspaceRoot, SessionId)</c> without ever falling back silently across workspaces.
/// </summary>
public static class SessionWorkspaceResolver
{
    public static SessionResolutionResult Resolve(
        SessionReference? reference,
        IEnumerable<string>? candidateWorkspaceRoots = null,
        IEnumerable<VehicleHistoryEntry>? historyEntries = null)
    {
        if (reference is null)
        {
            return SessionResolutionResult.NotFound("No session reference was provided.");
        }

        if (reference.IsLegacyAmbiguous || string.IsNullOrWhiteSpace(reference.WorkspaceRoot))
        {
            ImmutableArray<SessionReference> candidates = CollectCandidatesForSessionId(
                reference.SessionId,
                candidateWorkspaceRoots,
                historyEntries);

            if (candidates.Length > 0)
            {
                return SessionResolutionResult.Ambiguous(
                    candidates,
                    $"Legacy session reference '{reference.SessionId}' lacks an authoritative WorkspaceRoot and matches {candidates.Length} workspace candidate(s); explicit disambiguation is required.");
            }

            return SessionResolutionResult.WorkspaceMissing(
                $"Legacy session reference '{reference.SessionId}' lacks an authoritative WorkspaceRoot and no matching workspace session was found.");
        }

        return ResolveInWorkspace(
            reference.WorkspaceRoot,
            reference.SessionId,
            reference.EvidenceDigest,
            reference.DisplayLabel);
    }

    public static SessionResolutionResult ResolveInWorkspace(
        string workspaceRoot,
        string sessionId,
        string? evidenceDigest = null,
        string? displayLabel = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        string normalizedRoot = SessionReference.NormalizeWorkspaceRoot(workspaceRoot);
        string trimmedSessionId = sessionId.Trim();
        if (!SessionReference.IsValidSessionId(trimmedSessionId))
        {
            return SessionResolutionResult.NotFound(
                $"Session ID '{trimmedSessionId}' is not a valid OpenVehicleLab session identifier.");
        }

        if (!Directory.Exists(normalizedRoot))
        {
            return SessionResolutionResult.WorkspaceMissing(
                $"Workspace directory '{normalizedRoot}' does not exist on disk.");
        }

        string dbPath = WorkspacePaths.GetDatabasePath(normalizedRoot, trimmedSessionId);
        if (!File.Exists(dbPath))
        {
            return SessionResolutionResult.NotFound(
                $"Committed SQLite database '{WorkspacePaths.DatabaseFileName}' for session '{trimmedSessionId}' was not found in workspace '{normalizedRoot}'.");
        }

        var resolved = new SessionReference(
            normalizedRoot,
            trimmedSessionId,
            evidenceDigest,
            displayLabel,
            isLegacyAmbiguous: false);
        return SessionResolutionResult.Resolved(resolved);
    }

    public static SessionResolutionResult ResolveHistoryEntry(
        VehicleHistoryEntry? entry,
        IEnumerable<string>? candidateWorkspaceRoots = null)
    {
        if (entry is null)
        {
            return SessionResolutionResult.NotFound("No vehicle history entry was selected.");
        }

        if (string.IsNullOrWhiteSpace(entry.SessionId))
        {
            return SessionResolutionResult.NotFound(
                $"History entry '{entry.EntryId}' is not linked to a diagnostic session.");
        }

        SessionReference reference = SessionReference.FromHistoryEntry(entry);
        return Resolve(reference, candidateWorkspaceRoots, [entry]);
    }

    public static SessionResolutionResult ResolveAcrossWorkspaces(
        string sessionId,
        IEnumerable<string> workspaceRoots,
        IEnumerable<VehicleHistoryEntry>? historyEntries = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(workspaceRoots);

        string trimmedSessionId = sessionId.Trim();
        if (!SessionReference.IsValidSessionId(trimmedSessionId))
        {
            return SessionResolutionResult.NotFound(
                $"Session ID '{trimmedSessionId}' is not a valid OpenVehicleLab session identifier.");
        }

        var distinctRoots = new HashSet<string>(SessionReference.PathComparer);
        foreach (string root in workspaceRoots)
        {
            if (!string.IsNullOrWhiteSpace(root))
            {
                distinctRoots.Add(SessionReference.NormalizeWorkspaceRoot(root));
            }
        }

        if (historyEntries is not null)
        {
            foreach (VehicleHistoryEntry entry in historyEntries)
            {
                if (string.Equals(entry.SessionId, trimmedSessionId, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(entry.WorkspaceRoot))
                {
                    distinctRoots.Add(SessionReference.NormalizeWorkspaceRoot(entry.WorkspaceRoot));
                }
            }
        }

        var foundCandidates = ImmutableArray.CreateBuilder<SessionReference>();
        var missingRoots = new List<string>();

        foreach (string root in distinctRoots.OrderBy(static r => r, SessionReference.PathComparer))
        {
            if (!Directory.Exists(root))
            {
                missingRoots.Add(root);
                continue;
            }

            string dbPath = WorkspacePaths.GetDatabasePath(root, trimmedSessionId);
            if (File.Exists(dbPath))
            {
                foundCandidates.Add(new SessionReference(root, trimmedSessionId));
            }
        }

        if (foundCandidates.Count > 1)
        {
            return SessionResolutionResult.Ambiguous(
                foundCandidates.ToImmutable(),
                $"Session ID '{trimmedSessionId}' exists in {foundCandidates.Count} workspaces; choose a workspace-qualified reference.");
        }

        if (foundCandidates.Count == 1)
        {
            return SessionResolutionResult.Resolved(foundCandidates[0]);
        }

        if (missingRoots.Count > 0)
        {
            return SessionResolutionResult.WorkspaceMissing(
                $"Session '{trimmedSessionId}' could not be opened because workspace directory '{missingRoots[0]}' does not exist.");
        }

        return SessionResolutionResult.NotFound(
            $"Session '{trimmedSessionId}' was not found in any provided workspace.");
    }

    private static ImmutableArray<SessionReference> CollectCandidatesForSessionId(
        string sessionId,
        IEnumerable<string>? candidateWorkspaceRoots,
        IEnumerable<VehicleHistoryEntry>? historyEntries)
    {
        if (!SessionReference.IsValidSessionId(sessionId))
        {
            return [];
        }

        var candidates = new HashSet<SessionReference>(SessionReference.IdentityComparer);

        if (candidateWorkspaceRoots is not null)
        {
            foreach (string root in candidateWorkspaceRoots)
            {
                if (string.IsNullOrWhiteSpace(root))
                {
                    continue;
                }

                string normalized = SessionReference.NormalizeWorkspaceRoot(root);
                if (Directory.Exists(normalized)
                    && File.Exists(WorkspacePaths.GetDatabasePath(normalized, sessionId)))
                {
                    candidates.Add(new SessionReference(normalized, sessionId));
                }
            }
        }

        if (historyEntries is not null)
        {
            foreach (VehicleHistoryEntry entry in historyEntries)
            {
                if (string.Equals(entry.SessionId, sessionId, StringComparison.Ordinal)
                    && !string.IsNullOrWhiteSpace(entry.WorkspaceRoot))
                {
                    string normalized = SessionReference.NormalizeWorkspaceRoot(entry.WorkspaceRoot);
                    if (Directory.Exists(normalized)
                        && File.Exists(WorkspacePaths.GetDatabasePath(normalized, sessionId)))
                    {
                        candidates.Add(new SessionReference(normalized, sessionId, entry.EvidenceDigest, entry.Title));
                    }
                }
            }
        }

        return candidates
            .OrderBy(static c => c.WorkspaceRoot ?? string.Empty, SessionReference.PathComparer)
            .ThenBy(static c => c.SessionId, StringComparer.Ordinal)
            .ToImmutableArray();
    }
}
