namespace OpenVehicleLab.Core.Authorization;

/// <summary>One owner-reviewed, time-limited, build-bound permission for one device identity and scope.</summary>
public sealed record OpenGrant(
    OpenScope Scope,
    DeviceRole Role,
    string DeviceIdentity,
    string BuildId,
    DateTimeOffset IssuedUtc,
    DateTimeOffset ExpiresUtc,
    string ReviewedBy);
