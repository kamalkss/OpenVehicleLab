namespace OpenVehicleLab.Protocol.Messages;

public sealed record ErrorMessage(
    ushort ErrorCode,
    ushort DetailCode) : WireMessage;
