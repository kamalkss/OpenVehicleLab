using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Explicit result of workspace-qualified session resolution, refusing silent cross-workspace fallback
/// and exposing all conflicting candidates when disambiguation is required.
/// </summary>
public sealed record SessionResolutionResult(
    SessionResolutionKind Kind,
    SessionReference? ResolvedReference,
    ImmutableArray<SessionReference> Candidates,
    string DiagnosticMessage)
{
    public bool IsResolved => Kind == SessionResolutionKind.Resolved && ResolvedReference is not null;

    public static SessionResolutionResult Resolved(SessionReference reference, string? message = null)
    {
        ArgumentNullException.ThrowIfNull(reference);
        return new SessionResolutionResult(
            SessionResolutionKind.Resolved,
            reference,
            [reference],
            message ?? $"Resolved '{reference.SessionId}' in workspace '{reference.WorkspaceRoot}'.");
    }

    public static SessionResolutionResult Ambiguous(
        ImmutableArray<SessionReference> candidates,
        string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ImmutableArray<SessionReference> safeCandidates = candidates.IsDefault ? [] : candidates;
        return new SessionResolutionResult(
            SessionResolutionKind.Ambiguous,
            ResolvedReference: null,
            safeCandidates,
            message);
    }

    public static SessionResolutionResult WorkspaceMissing(
        string message,
        ImmutableArray<SessionReference> candidates = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ImmutableArray<SessionReference> safeCandidates = candidates.IsDefault ? [] : candidates;
        return new SessionResolutionResult(
            SessionResolutionKind.WorkspaceMissing,
            ResolvedReference: null,
            safeCandidates,
            message);
    }

    public static SessionResolutionResult NotFound(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new SessionResolutionResult(
            SessionResolutionKind.NotFound,
            ResolvedReference: null,
            [],
            message);
    }
}
