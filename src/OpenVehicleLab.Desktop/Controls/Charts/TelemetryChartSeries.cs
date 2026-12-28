using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>One signal ready to draw. No polyline crosses a declared gap or an invalid sample.</summary>
internal sealed record TelemetryChartSeries(
    string SignalId,
    string Name,
    string Unit,
    double MinValue,
    double MaxValue,
    ImmutableArray<ImmutableArray<SignalChartPoint>> Polylines,
    ImmutableArray<SignalChartPoint> Invalid,
    ImmutableArray<TelemetryChartGap> Gaps)
{
    public static TelemetryChartSeries From(SignalChartProjection projection)
    {
        ArgumentNullException.ThrowIfNull(projection);
        double[] breaks = [.. projection.GapMarkers, .. projection.InvalidMarkers.Select(static p => p.TimeCoordinate)];
        double[] recorded = [.. projection.SegmentRuns.SelectMany(static r => r.Points).Concat(projection.InvalidMarkers).Select(static p => p.TimeCoordinate)];

        // The projection already splits its runs. Splitting again means a careless caller cannot bridge a loss.
        var polylines = ImmutableArray.CreateBuilder<ImmutableArray<SignalChartPoint>>();
        foreach (SignalChartSegmentRun run in projection.SegmentRuns)
        {
            var line = ImmutableArray.CreateBuilder<SignalChartPoint>();
            foreach (SignalChartPoint point in run.Points)
            {
                if (line.Count > 0 && breaks.Any(b => b >= line[^1].TimeCoordinate && b <= point.TimeCoordinate))
                {
                    polylines.Add(line.ToImmutable());
                    line.Clear();
                }

                line.Add(point);
            }

            if (line.Count > 0)
            {
                polylines.Add(line.ToImmutable());
            }
        }

        ImmutableArray<TelemetryChartGap> gaps =
        [
            .. projection.GapMarkers.Select(gap => new TelemetryChartGap(
                gap,
                recorded.Where(t => t <= gap).DefaultIfEmpty(gap).Max(),
                recorded.Where(t => t >= gap).DefaultIfEmpty(gap).Min())),
        ];

        return new TelemetryChartSeries(
            projection.SignalId,
            projection.DisplayName,
            projection.ValueUnit,
            projection.MinValue,
            projection.MaxValue,
            polylines.ToImmutable(),
            projection.InvalidMarkers,
            gaps);
    }
}
