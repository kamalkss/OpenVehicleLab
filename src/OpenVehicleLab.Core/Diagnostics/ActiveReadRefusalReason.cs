namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SB14 offline model. Why an operation was not issued. Every refusal leaves nothing outstanding.</summary>
internal enum ActiveReadRefusalReason
{
    InvalidDeadline,
    UnknownResponder,
    NotAllowlistedByHost,
    NoVerifiedDefinition,
    MultiFrameRefused,
    SupportNotDeclared,
    DeclaredUnsupported,
    RequestOutstanding,
    QuietPeriod,
    NotAllowlistedByResponder,
    NotModelledByResponder,
    PoisonedAfterTimeout,
    CapacityExhausted,
}
