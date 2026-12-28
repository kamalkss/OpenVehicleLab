namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>SAE J1979 Service 01/02 PID 0x03 per-fuel-system operating state bitmask values.</summary>
public enum ObdFuelSystemState : byte
{
    NotReported = 0x00,
    OpenLoopInsufficientEngineTemp = 0x01,
    ClosedLoopUsingO2Feedback = 0x02,
    OpenLoopDueToLoadOrDecelFuelCut = 0x04,
    OpenLoopDueToSystemFailure = 0x08,
    ClosedLoopWithO2FeedbackFault = 0x10,
}
