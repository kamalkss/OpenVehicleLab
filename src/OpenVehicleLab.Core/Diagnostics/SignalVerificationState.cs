namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>What supports the meaning of one signal (ovl.vehicle-def.v2). The first, and the last three, never allow asking.</summary>
public enum SignalVerificationState
{
    Candidate,
    CorroboratedCommunity,
    OpenSourceSupported,
    ReproducibleCapture,
    IndependentlyExperimentallyVerified,
    OemDocumented,
    StandardDocumented,
    Conflicting,
    Unknown,
    DemonstratedUnsupported,
}
