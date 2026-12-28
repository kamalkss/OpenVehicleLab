namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Why a moment of a recording was marked. The numbers are saved, so they never change their meaning.</summary>
public enum EventBookmarkKind : byte
{
    ManualMark = 1,
    StumbleOrHesitation = 2,
    NoiseOrVibration = 3,
    SteadyCondition = 4,
    AutoDtcAppeared = 5,
    AutoMilChanged = 6,
}
