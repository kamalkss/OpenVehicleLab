namespace OpenVehicleLab.Core.Authorization;

/// <summary>
/// Outcome of a pre-open authorization check. A denied decision carries a reason a UI can show without opening anything.
/// Messages never contain device identity strings, policy paths or other local identifying material.
/// </summary>
public sealed record OpenDecision
{
    private OpenDecision(bool isAllowed, OpenDenialReason reason, string message, EndpointSnapshot? endpoint)
    {
        IsAllowed = isAllowed;
        Reason = reason;
        Message = message;
        Endpoint = endpoint;
    }

    public bool IsAllowed { get; }

    public OpenDenialReason Reason { get; }

    public string Message { get; }

    /// <summary>The single endpoint that was authorized; null when denied.</summary>
    public EndpointSnapshot? Endpoint { get; }

    public static OpenDecision Allow(EndpointSnapshot endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        return new OpenDecision(true, OpenDenialReason.None, "Authorized.", endpoint);
    }

    public static OpenDecision Deny(OpenDenialReason reason, string message)
    {
        if (reason == OpenDenialReason.None)
        {
            throw new ArgumentException("A denial needs a reason.", nameof(reason));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new OpenDecision(false, reason, message, null);
    }
}
