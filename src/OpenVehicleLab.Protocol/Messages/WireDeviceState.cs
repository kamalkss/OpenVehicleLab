namespace OpenVehicleLab.Protocol.Messages;

public enum WireDeviceState : uint
{
    Running = 1,
    Stopping = 2,
    TerminalComplete = 3,
    Faulted = 4
}
