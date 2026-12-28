using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.KeyMoments;

/// <summary>One moment of a recording worth looking at.</summary>
/// <param name="TimestampTicks">A recorded time on the clock of <paramref name="ClockSegmentId"/>, never a calculated one.</param>
/// <param name="Seconds">Null when that clock has no rate.</param>
/// <param name="PrimarySignalIds">At most four signals to draw. The first one has a reading at this time, when there is one.</param>
public sealed record SessionKeyMoment(
    KeyMomentKind Kind,
    string Title,
    string Detail,
    int ClockSegmentId,
    long TimestampTicks,
    decimal? Seconds,
    ImmutableArray<string> PrimarySignalIds,
    KeyMomentSeverity Severity);
