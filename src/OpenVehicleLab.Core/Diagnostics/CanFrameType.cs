namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Classic CAN frame kind used as part of the frame key. A remote request never carries data bytes.</summary>
public enum CanFrameType : byte
{
    Data = 1,
    RemoteRequest = 2,
    Error = 3,
}
