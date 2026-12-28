using OpenVehicleLab.Protocol.Messages;

namespace OpenVehicleLab.Protocol.Framing;

public readonly record struct WireFrameHeader(
    byte ProtocolMajor,
    byte ProtocolMinor,
    WireMessageType MessageType,
    byte Flags,
    ushort PayloadLength,
    ushort Reserved,
    ulong BootId,
    ulong TransportSequence,
    ulong DeviceTicks);
