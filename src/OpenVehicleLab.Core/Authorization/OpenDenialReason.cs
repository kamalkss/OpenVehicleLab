namespace OpenVehicleLab.Core.Authorization;

/// <summary>Why a physical open was refused. Anything already opened when it was found out is closed again.</summary>
public enum OpenDenialReason
{
    None,
    PolicyMissing,
    PolicyUnreadable,
    PolicyInvalid,
    PolicyInsideRepository,
    ScopeNotGranted,
    BuildMismatch,
    Expired,
    NotYetValid,
    EndpointNotFound,
    EndpointAmbiguous,
    IdentityUnavailable,
    IdentityMismatch,
    LogOnlyEndpoint,
    RoleMismatch,
    ArrivalChanged,
    ArrivalUnavailable,
    DurationExceedsGrant,
    EndpointListUnavailable,

    /// <summary>A Bluetooth LE device that is not paired in Windows.</summary>
    NotPaired,

    /// <summary>A Bluetooth LE device that offers none of the reviewed adapter services.</summary>
    ProfileNotReviewed,
}
