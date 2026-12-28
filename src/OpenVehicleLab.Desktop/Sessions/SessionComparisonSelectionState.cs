using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Tracks the exact workspace-qualified comparison selection <c>(SessionA, SessionB, SignalId)</c>
/// and immediately invalidates any cached <see cref="SessionComparisonResult"/> whenever either
/// endpoint selector or signal changes.
/// </summary>
public sealed class SessionComparisonSelectionState
{
    public SessionReference? SessionA { get; private set; }

    public SessionReference? SessionB { get; private set; }

    public string? SignalId { get; private set; }

    public SessionComparisonResult? CachedResult { get; private set; }

    public bool HasValidCachedResult => CachedResult is not null;

    public bool IsReadyToCompare =>
        SessionA is { IsLegacyAmbiguous: false, WorkspaceRoot: not null }
        && SessionB is { IsLegacyAmbiguous: false, WorkspaceRoot: not null }
        && !string.IsNullOrWhiteSpace(SignalId);

    public string ComparisonDisplayLabel
    {
        get
        {
            string labelA = FormatEndpointLabel(SessionA);
            string labelB = FormatEndpointLabel(SessionB);
            string signal = string.IsNullOrWhiteSpace(SignalId) ? "(no signal)" : SignalId;
            return $"{labelA} vs {labelB} — {signal}";
        }
    }

    public bool SetSessionA(SessionReference? sessionA)
    {
        if (AreSameSelectionEndpoint(SessionA, sessionA))
        {
            return false;
        }

        SessionA = sessionA;
        InvalidateResult();
        return true;
    }

    public bool SetSessionB(SessionReference? sessionB)
    {
        if (AreSameSelectionEndpoint(SessionB, sessionB))
        {
            return false;
        }

        SessionB = sessionB;
        InvalidateResult();
        return true;
    }

    public bool SetSignalId(string? signalId)
    {
        string? normalized = string.IsNullOrWhiteSpace(signalId) ? null : signalId.Trim();
        if (string.Equals(SignalId, normalized, StringComparison.Ordinal))
        {
            return false;
        }

        SignalId = normalized;
        InvalidateResult();
        return true;
    }

    public bool UpdateSelection(SessionReference? sessionA, SessionReference? sessionB, string? signalId)
    {
        string? normalizedSignal = string.IsNullOrWhiteSpace(signalId) ? null : signalId.Trim();
        bool changed = !AreSameSelectionEndpoint(SessionA, sessionA)
            || !AreSameSelectionEndpoint(SessionB, sessionB)
            || !string.Equals(SignalId, normalizedSignal, StringComparison.Ordinal);

        if (!changed)
        {
            return false;
        }

        SessionA = sessionA;
        SessionB = sessionB;
        SignalId = normalizedSignal;
        InvalidateResult();
        return true;
    }

    public void SetComparisonResult(SessionComparisonResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!IsReadyToCompare)
        {
            throw new InvalidOperationException(
                "Cannot cache a comparison result while SessionA, SessionB, or SignalId is unset or ambiguous.");
        }

        CachedResult = result;
    }

    /// <summary>
    /// Atomically stores <paramref name="result"/> only if the current selection still matches
    /// <paramref name="expectedA"/>, <paramref name="expectedB"/>, and <paramref name="expectedSignalId"/>.
    /// Returns <c>false</c> and leaves <see cref="CachedResult"/> cleared if a delayed comparison
    /// completed after the user changed selectors.
    /// </summary>
    public bool TryCommitResult(
        SessionComparisonResult result,
        SessionReference? expectedA,
        SessionReference? expectedB,
        string? expectedSignalId)
    {
        ArgumentNullException.ThrowIfNull(result);
        string? normalizedExpectedSignal = string.IsNullOrWhiteSpace(expectedSignalId) ? null : expectedSignalId.Trim();
        if (!IsReadyToCompare
            || !AreSameSelectionEndpoint(SessionA, expectedA)
            || !AreSameSelectionEndpoint(SessionB, expectedB)
            || !string.Equals(SignalId, normalizedExpectedSignal, StringComparison.Ordinal))
        {
            return false;
        }

        CachedResult = result;
        return true;
    }

    public void InvalidateResult()
    {
        CachedResult = null;
    }

    public static string FormatEndpointLabel(SessionReference? session) =>
        session is null
            ? "(unselected)"
            : session.FormatWorkspaceQualifiedLabel();

    private static bool AreSameSelectionEndpoint(SessionReference? left, SessionReference? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        return SessionReference.IdentityComparer.Equals(left, right)
            && string.Equals(left.EvidenceDigest, right.EvidenceDigest, StringComparison.Ordinal)
            && string.Equals(left.DisplayLabel, right.DisplayLabel, StringComparison.Ordinal);
    }
}
