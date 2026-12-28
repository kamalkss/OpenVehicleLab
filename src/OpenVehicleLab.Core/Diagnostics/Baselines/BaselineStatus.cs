namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Whether the healthy recordings could be used at all.</summary>
public enum BaselineStatus
{
    Ready = 0,
    InsufficientSessions = 1,
    OriginMismatch = 2,
    VehicleMismatch = 3,
}
