using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;

namespace OpenVehicleLab.Protocol.Parsing;

/// <summary>
/// Owned result of a completed wire-frame parse attempt.
/// When <see cref="Status"/> is <see cref="WireParseStatus.Ok"/>, <see cref="Message"/> carries
/// defensively copied payload data independent of the parser's internal buffers.
/// </summary>
public sealed record WireParseResult(
    WireParseStatus Status,
    WireFrameHeader Header,
    WireMessage? Message);
