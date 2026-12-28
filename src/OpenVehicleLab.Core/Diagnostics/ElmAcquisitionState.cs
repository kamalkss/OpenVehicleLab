namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit single-owner lifecycle state for ELM/STN diagnostic adapter acquisition.</summary>
public enum ElmAcquisitionState
{
    Disconnected = 0,
    Connecting = 1,
    Ready = 2,
    Recording = 3,
    Stopping = 4,
    Faulted = 5,
}
