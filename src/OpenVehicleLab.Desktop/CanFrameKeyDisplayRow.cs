namespace OpenVehicleLab.Desktop;

/// <summary>Display projection of one frame key summary (bounded list, at most the projection key cap).</summary>
public sealed record CanFrameKeyDisplayRow(
    string Segment,
    string Bus,
    string Id,
    string Flags,
    string Count,
    string Rate,
    string LastBytes,
    long FirstAppendIndex,
    long LastAppendIndex);
