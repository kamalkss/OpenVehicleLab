namespace OpenVehicleLab.Protocol.Messages;

public enum WireMessageType : byte
{
    Hello = 0x01,
    SyntheticObservation = 0x02,
    DeviceStatus = 0x03,
    Error = 0x04,
    CanFrameObservation = 0x05,
    ClockHeartbeat = 0x06
}
