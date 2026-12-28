namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Identity of a frame stream: session, clock segment, bus, identifier width, identifier and frame type.
/// Standard 0x100 and extended 0x100 are different keys, as are data and remote-request frames.
/// </summary>
public readonly record struct CanFrameKey(
    string SessionId,
    int SegmentId,
    ushort BusId,
    bool IsExtended,
    uint CanId,
    CanFrameType FrameType)
{
    public string IdText => IsExtended ? $"0x{CanId:X8}" : $"0x{CanId:X3}";
}
