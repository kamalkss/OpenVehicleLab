using System.Collections.Immutable;

namespace OpenVehicleLab.Protocol.Messages;

public sealed record CanFrameObservationMessage(
    ulong ObservationSequence,
    ushort BusId,
    uint CanId,
    CanFrameOptions CanOptions,
    byte Dlc,
    ImmutableArray<byte> Data) : WireMessage;
