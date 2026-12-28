using System.IO;
using System.Security.Cryptography;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Unambiguous workspace-qualified session identity (<c>(NormalizedWorkspaceRoot, SessionId)</c>).
/// <para>
/// Legacy history entries that lack a <see cref="WorkspaceRoot"/> are represented explicitly with
/// <see cref="IsLegacyAmbiguous"/> set to <c>true</c> and MUST be disambiguated before opening.
/// </para>
/// </summary>
public sealed record SessionReference
{
    public const string LegacyEntryIdPrefix = "sess-";

    public SessionReference(
        string? workspaceRoot,
        string sessionId,
        string? evidenceDigest = null,
        string? displayLabel = null,
        bool isLegacyAmbiguous = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        string trimmedSessionId = sessionId.Trim();

        if (isLegacyAmbiguous)
        {
            WorkspaceRoot = string.IsNullOrWhiteSpace(workspaceRoot)
                ? null
                : NormalizeWorkspaceRoot(workspaceRoot);
            SessionId = trimmedSessionId;
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
            WorkspaceRoot = NormalizeWorkspaceRoot(workspaceRoot);
            SessionId = WorkspacePaths.ValidateSessionId(trimmedSessionId);
        }

        EvidenceDigest = string.IsNullOrWhiteSpace(evidenceDigest) ? null : evidenceDigest.Trim();
        DisplayLabel = string.IsNullOrWhiteSpace(displayLabel) ? null : displayLabel.Trim();
        IsLegacyAmbiguous = isLegacyAmbiguous;
    }

    /// <summary>
    /// Normalized absolute workspace root path, or <c>null</c> only when <see cref="IsLegacyAmbiguous"/> is <c>true</c>.
    /// </summary>
    public string? WorkspaceRoot { get; init; }

    /// <summary>
    /// Session identifier within <see cref="WorkspaceRoot"/>.
    /// </summary>
    public string SessionId { get; init; }

    /// <summary>
    /// Optional SHA-256 evidence digest for provenance display only.
    /// Digest alone does NOT uniquely identify two runs with identical evidence across workspaces or sessions.
    /// </summary>
    public string? EvidenceDigest { get; init; }

    /// <summary>
    /// Optional caller-supplied display label.
    /// </summary>
    public string? DisplayLabel { get; init; }

    /// <summary>A name for people, such as "Lexus IS250, 24 Dec, 14:20". For display only.</summary>
    public string? FriendlyName { get; init; }

    /// <summary>
    /// <c>true</c> when the reference originated from a legacy record lacking an authoritative <see cref="WorkspaceRoot"/>.
    /// </summary>
    public bool IsLegacyAmbiguous { get; init; }

    /// <summary>
    /// Platform-appropriate path comparison for normalized workspace roots.
    /// </summary>
    public static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Platform-appropriate path comparer for normalized workspace roots.
    /// </summary>
    public static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    /// <summary>
    /// Equality comparer matching strictly by <c>(NormalizedWorkspaceRoot, SessionId, IsLegacyAmbiguous)</c>,
    /// ignoring optional provenance metadata such as <see cref="EvidenceDigest"/> and <see cref="DisplayLabel"/>.
    /// </summary>
    public static IEqualityComparer<SessionReference> IdentityComparer { get; } =
        EqualityComparer<SessionReference>.Create(
            static (left, right) =>
            {
                if (ReferenceEquals(left, right))
                {
                    return true;
                }

                if (left is null || right is null)
                {
                    return false;
                }

                return left.IsLegacyAmbiguous == right.IsLegacyAmbiguous
                    && string.Equals(left.WorkspaceRoot, right.WorkspaceRoot, PathComparison)
                    && string.Equals(left.SessionId, right.SessionId, StringComparison.Ordinal);
            },
            static item =>
            {
                var hc = new HashCode();
                hc.Add(item.IsLegacyAmbiguous);
                hc.Add(item.WorkspaceRoot, PathComparer);
                hc.Add(item.SessionId, StringComparer.Ordinal);
                return hc.ToHashCode();
            });

    /// <summary>
    /// Effective human-readable label showing session ID and workspace root.
    /// </summary>
    public string EffectiveDisplayLabel =>
        DisplayLabel is not null
            ? $"{DisplayLabel} ({SessionId} @ {WorkspaceRoot ?? "legacy/unknown workspace"})"
            : FormatWorkspaceQualifiedLabel();

    public string FormatWorkspaceQualifiedLabel() =>
        $"{SessionId} [{WorkspaceRoot ?? "legacy/unknown workspace"}]";

    public bool HasSameIdentity(SessionReference? other) =>
        IdentityComparer.Equals(this, other);

    public static string NormalizeWorkspaceRoot(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        string fullPath = Path.GetFullPath(workspaceRoot.Trim());
        return Path.TrimEndingDirectorySeparator(fullPath);
    }

    public static bool IsValidSessionId(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 64)
        {
            return false;
        }

        foreach (char c in sessionId)
        {
            bool allowed =
                (c >= 'a' && c <= 'z')
                || (c >= 'A' && c <= 'Z')
                || (c >= '0' && c <= '9')
                || c is '-' or '_';
            if (!allowed)
            {
                return false;
            }
        }

        return true;
    }

    public static SessionReference CreateLegacyAmbiguous(
        string sessionId,
        string? evidenceDigest = null,
        string? displayLabel = null) =>
        new(
            workspaceRoot: null,
            sessionId: sessionId,
            evidenceDigest: evidenceDigest,
            displayLabel: displayLabel,
            isLegacyAmbiguous: true);

    public static SessionReference FromLoadedSession(LoadedDiagnosticSession session, string? displayLabel = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new SessionReference(
            session.WorkspaceRoot,
            session.SessionId,
            session.Report.EvidenceDigest,
            displayLabel);
    }

    public static SessionReference FromHistoryEntry(VehicleHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (string.IsNullOrWhiteSpace(entry.SessionId))
        {
            throw new ArgumentException("VehicleHistoryEntry does not reference a session.", nameof(entry));
        }

        if (string.IsNullOrWhiteSpace(entry.WorkspaceRoot))
        {
            return CreateLegacyAmbiguous(entry.SessionId, entry.EvidenceDigest, entry.Title);
        }

        return new SessionReference(
            entry.WorkspaceRoot,
            entry.SessionId,
            entry.EvidenceDigest,
            entry.Title,
            isLegacyAmbiguous: false);
    }

    /// <summary>
    /// Computes a deterministic, workspace-qualified history entry ID:
    /// <c>sess-{16-hex-sha256(canonicalWorkspace + "\n" + sessionId)}-{sessionId}</c>.
    /// <para>
    /// Distinct workspaces sharing the same <paramref name="sessionId"/> (for example <c>run1</c>)
    /// always produce distinct entry IDs in <see cref="LocalVehicleHistoryStore"/>, and never collide
    /// with legacy <c>sess-{sessionId}</c> identifiers.
    /// </para>
    /// </summary>
    public static string CreateHistoryAssociationEntryId(string workspaceRoot, string sessionId)
    {
        string normalizedRoot = NormalizeWorkspaceRoot(workspaceRoot);
        string validSessionId = WorkspacePaths.ValidateSessionId(sessionId);
        string canonicalRoot = OperatingSystem.IsWindows()
            ? normalizedRoot.ToUpperInvariant()
            : normalizedRoot;

        byte[] input = Encoding.UTF8.GetBytes($"{canonicalRoot}\n{validSessionId}");
        byte[] hash = SHA256.HashData(input);
        string shortHex = Convert.ToHexStringLower(hash.AsSpan(0, 8));
        return $"{LegacyEntryIdPrefix}{shortHex}-{validSessionId}";
    }

    /// <summary>
    /// Formats the legacy pre-D4 history association ID (<c>sess-{sessionId}</c>) for compatibility checks.
    /// </summary>
    public static string CreateLegacyHistoryAssociationEntryId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return $"{LegacyEntryIdPrefix}{sessionId.Trim()}";
    }

    public static bool IsWorkspaceQualifiedHistoryEntryId(string? entryId, string workspaceRoot, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(workspaceRoot) || !IsValidSessionId(sessionId))
        {
            return false;
        }

        string expected = CreateHistoryAssociationEntryId(workspaceRoot, sessionId);
        return string.Equals(entryId, expected, StringComparison.Ordinal);
    }

    public static bool IsLegacyHistoryEntryId(string? entryId, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(entryId) || string.IsNullOrWhiteSpace(sessionId))
        {
            return false;
        }

        return string.Equals(entryId, CreateLegacyHistoryAssociationEntryId(sessionId), StringComparison.Ordinal);
    }
}
