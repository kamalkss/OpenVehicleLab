namespace OpenVehicleLab.Protocol.Messages;

[Flags]
public enum CanFrameOptions : byte
{
    None = 0,
    ExtendedId = 0x01,
    RemoteTransmissionRequest = 0x02,
    ErrorFrame = 0x04,
}
