using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>One metric over the recordings, oldest first.</summary>
/// <param name="MissingSessionsCount">Recordings without this value. They are left out of the line.</param>
public sealed record TrendSeries(
    TrendMetricKind Metric,
    string Title,
    string Unit,
    ImmutableArray<TrendPoint> Points,
    int MissingSessionsCount,
    string SummaryNote);
