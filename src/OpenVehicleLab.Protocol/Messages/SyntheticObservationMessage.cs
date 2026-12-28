using System.Collections.Immutable;

namespace OpenVehicleLab.Protocol.Messages;

/// <summary>
/// Owned, defensively copied synthetic observation payload emitted by the wire parser.
/// </summary>
public sealed record SyntheticObservationMessage(
    ulong ObservationSequence,
    ushort ChannelId,
    byte FormatTag,
    ImmutableArray<byte> RawPayload) : WireMessage;
