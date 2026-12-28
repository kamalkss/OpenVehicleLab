namespace OpenVehicleLab.Protocol.Messages;

public sealed record HelloMessage(
    ulong TickFrequencyHz,
    ulong ResolutionTicks,
    ushort CapabilityFlags,
    byte OriginTag) : WireMessage;
