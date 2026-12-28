namespace OpenVehicleLab.Desktop;

/// <summary>Display projection of one committed raw CAN record. AppendIndex is the original, never renumbered position.</summary>
public sealed record CanFrameDisplayRow(
    long AppendIndex,
    string Segment,
    string Ticks,
    string Bus,
    string Id,
    string Flags,
    string Dlc,
    string Bytes,
    string Count,
    string Rate,
    string Quality,
    string Sequence = "-");
