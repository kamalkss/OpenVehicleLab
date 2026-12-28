using System.Collections.Immutable;
using System.Windows;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>What the chart shows: either series on a common time axis, or the reason there is nothing to show.</summary>
internal sealed record TelemetryChartData(
    string? Message,
    ImmutableArray<TelemetryChartSeries> Series,
    double MinTime,
    double MaxTime,
    string TimeUnit,
    bool SharedValueAxis,
    bool WasTruncated)
{
    /// <summary>True when the readout lists every trace at the inspected time, not only the inspected sample.</summary>
    public bool AllTraces { get; init; }

    public ImmutableArray<(double Time, string Label)> Markers { get; init; } = [];

    public static char Letter(int series) => (char)('A' + series);

    /// <summary>Samples closer together on screen than this count as the same position.</summary>
    private const double SamePositionPixels = 0.5;

    /// <summary>Every inspectable sample in time order, the order the arrow keys follow.</summary>
    public ImmutableArray<TelemetryChartSample> Samples { get; } =
    [
        .. Series
            .SelectMany(static (series, index) =>
                series.Polylines.SelectMany(static line => line)
                    .Select(point => new TelemetryChartSample(index, series.SignalId, point, IsValid: true))
                    .Concat(series.Invalid.Select(point => new TelemetryChartSample(index, series.SignalId, point, IsValid: false))))
            .OrderBy(static s => s.Point.TimeCoordinate)
            .ThenBy(static s => s.SeriesIndex)
            .ThenBy(static s => s.Point.AppendIndex ?? long.MaxValue)
            .ThenBy(static s => s.Point.TimestampTicks),
    ];

    /// <summary>Several traces take precedence over a comparison, and that over a single projection.</summary>
    public static TelemetryChartData From(
        SignalChartProjection? single, DualSignalChartProjection? dual, MultiSignalChartProjection? multi = null)
    {
        if (multi is not null)
        {
            string? why = FirstReason([multi.UnavailableReason, .. multi.Traces.Select(static t => t.EmptyReason)]);
            if (why is not null || multi.Traces.IsDefaultOrEmpty)
            {
                return Nothing(why ?? "No chart data.");
            }

            ImmutableArray<TelemetryChartSeries> traces = [.. multi.Traces.Select(TelemetryChartSeries.From)];
            bool oneScale = traces.All(t => t.MinValue == traces[0].MinValue && t.MaxValue == traces[0].MaxValue && t.Unit == traces[0].Unit);
            return new TelemetryChartData(
                null, traces, multi.SharedMinTime, multi.SharedMaxTime, multi.Traces[0].TimeAxisUnit, oneScale,
                multi.Traces.Any(static t => t.WasTruncated))
            {
                AllTraces = true,
                Markers = [.. multi.Markers.Select(static m => (m.Time, m.Label))],
            };
        }

        if (dual is not null)
        {
            string? reason = FirstReason(dual.UnavailableReason, dual.Primary.EmptyReason, dual.Secondary.EmptyReason);
            if (reason is not null)
            {
                return Nothing(reason);
            }

            TelemetryChartSeries a = TelemetryChartSeries.From(dual.Primary);
            TelemetryChartSeries b = TelemetryChartSeries.From(dual.Secondary);
            if (dual.SharedValueAxis)
            {
                double min = Math.Min(a.MinValue, b.MinValue);
                double max = Math.Max(a.MaxValue, b.MaxValue);
                a = a with { MinValue = min, MaxValue = max };
                b = b with { MinValue = min, MaxValue = max };
            }

            return new TelemetryChartData(
                null, [a, b], dual.SharedMinTime, dual.SharedMaxTime, dual.Primary.TimeAxisUnit, dual.SharedValueAxis,
                dual.Primary.WasTruncated || dual.Secondary.WasTruncated);
        }

        if (single is null)
        {
            return Nothing("No chart data.");
        }

        return FirstReason(single.EmptyReason) is string empty
            ? Nothing(empty)
            : new TelemetryChartData(
                null, [TelemetryChartSeries.From(single)], single.MinTime, single.MaxTime, single.TimeAxisUnit,
                SharedValueAxis: true, single.WasTruncated);
    }

    public bool IsInGap(double time) => Series.Any(series => series.Gaps.Any(gap => time > gap.Start && time < gap.End));

    public bool IsInGap(int series, double time) => Series[series].Gaps.Any(gap => time > gap.Start && time < gap.End);

    /// <summary>The recorded sample of one trace nearest in time, or null before its first and after its last sample.</summary>
    public TelemetryChartSample? SampleAt(int series, double time)
    {
        TelemetryChartSample[] own = [.. Samples.Where(s => s.SeriesIndex == series)];
        return own.Length == 0 || time < own[0].Point.TimeCoordinate || time > own[^1].Point.TimeCoordinate
            ? null
            : own.MinBy(s => Math.Abs(s.Point.TimeCoordinate - time));
    }

    /// <summary>
    /// The recorded sample nearest to the cursor horizontally. Height only decides between series sampled at the
    /// same instant. Nothing is ever interpolated; on an exact tie the earlier sample wins.
    /// </summary>
    public TelemetryChartSample? Nearest(Point cursor, TelemetryChartLayout layout)
    {
        TelemetryChartSample? best = null;
        double bestX = double.MaxValue;
        double bestY = double.MaxValue;
        foreach (TelemetryChartSample sample in Samples)
        {
            Point at = layout.Locate(this, sample);
            double x = Math.Abs(at.X - cursor.X);
            double y = Math.Abs(at.Y - cursor.Y);
            bool closer = x < bestX - SamePositionPixels;
            bool sameInstant = best is not null && sample.Point.TimeCoordinate == best.Point.TimeCoordinate && y < bestY;
            if (closer || sameInstant)
            {
                (best, bestX, bestY) = (sample, x, y);
            }
        }

        return best;
    }

    private static TelemetryChartData Nothing(string message) => new(message, [], 0, 1, string.Empty, false, false);

    private static string? FirstReason(params string?[] reasons) => reasons.FirstOrDefault(static r => !string.IsNullOrWhiteSpace(r));
}
