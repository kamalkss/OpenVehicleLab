namespace OpenVehicleLab.Core.Diagnostics.KeyMoments;

/// <summary>Why a moment may deserve a look first. It says nothing about the health of the car.</summary>
public enum KeyMomentSeverity
{
    Info,
    Caution,
    Fault,
}
