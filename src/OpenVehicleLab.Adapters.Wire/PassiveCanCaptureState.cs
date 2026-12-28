namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Bounded passive CAN capture lifecycle states aligned with DATA_PATH.md.
/// </summary>
public enum PassiveCanCaptureState
{
    Idle = 0,
    Starting = 1,
    Capturing = 2,
    Quiescing = 3,
    Draining = 4,
    Complete = 5,
    Incomplete = 6,
    Faulted = 7,
}
