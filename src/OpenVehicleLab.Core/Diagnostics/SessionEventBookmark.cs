namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>A marked moment of a saved recording.</summary>
/// <param name="Seconds">Time on the clock of <paramref name="ClockSegmentId"/>. Null when that clock has no rate.</param>
public sealed record SessionEventBookmark(
    long AppendIndex,
    int ClockSegmentId,
    long TimestampTicks,
    double? Seconds,
    EventBookmarkKind Kind,
    string Tag,
    string? Note);
