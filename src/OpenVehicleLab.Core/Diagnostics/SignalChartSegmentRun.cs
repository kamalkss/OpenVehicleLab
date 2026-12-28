using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One contiguous polyline run within a single clock segment without intervening invalid samples or gaps.</summary>
public sealed record SignalChartSegmentRun(
    ImmutableArray<SignalChartPoint> Points);
