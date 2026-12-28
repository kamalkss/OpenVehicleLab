using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One to four signals of one clock segment over one common time window. Each trace keeps its own samples and its own
/// times: nothing is resampled or aligned.
/// </summary>
public sealed record MultiSignalChartProjection(
    ImmutableArray<SignalChartProjection> Traces,
    int? ClockSegmentId,
    ImmutableArray<int> AvailableClockSegments,
    double SharedMinTime,
    double SharedMaxTime,
    string? UnavailableReason,
    ImmutableArray<ChartMarker> Markers)
{
    public const int MaxTraces = 4;

    /// <param name="shareAxisByUnit">Give traces of the same unit one common value range.</param>
    /// <param name="markers">Marked moments on the same time axis; those outside the window are left out.</param>
    /// <param name="aroundTicks">Centre a long recording on this moment instead of showing the newest samples.</param>
    public static MultiSignalChartProjection Build(
        DiagnosticInvestigationReport report,
        IReadOnlyList<DiagnosticSensorCatalogRow> rows,
        int? requestedClockSegmentId = null,
        bool shareAxisByUnit = false,
        IEnumerable<ChartMarker>? markers = null,
        long? aroundTicks = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(rows);
        if (rows.Count > MaxTraces)
        {
            throw new ArgumentException($"At most {MaxTraces} signals can be drawn together.", nameof(rows));
        }

        if (rows.Count == 0)
        {
            return Unavailable([], [], "Select one to four sensors to compare.");
        }

        SignalChartProjection[] traces = [.. rows.Select(row => SignalChartProjection.Build(report, row, requestedClockSegmentId, aroundTicks: aroundTicks))];
        ImmutableArray<int> shared =
        [
            .. traces.Skip(1)
                .Aggregate(traces[0].AvailableClockSegments.AsEnumerable(), static (common, t) => common.Intersect(t.AvailableClockSegments))
                .Order(),
        ];
        if (shared.IsEmpty)
        {
            return Unavailable([.. traces], shared, "These sensors were not recorded on a common clock segment, so they are not drawn together.");
        }

        int? wanted = requestedClockSegmentId ?? traces[0].SelectedClockSegmentId;
        int segment = wanted is { } id && shared.Contains(id) ? id : shared[0];
        for (int i = 0; i < traces.Length; i++)
        {
            if (traces[i].SelectedClockSegmentId != segment)
            {
                traces[i] = SignalChartProjection.Build(report, rows[i], segment, aroundTicks: aroundTicks);
            }
        }

        if (traces.Select(static t => t.EmptyReason).FirstOrDefault(static r => !string.IsNullOrWhiteSpace(r)) is { } empty)
        {
            return Unavailable([.. traces], shared, empty) with { ClockSegmentId = segment };
        }

        double min = traces.Min(static t => t.MinTime);
        double max = traces.Max(static t => t.MaxTime);
        if (max - min < 1e-9)
        {
            max = min + 1.0;
        }

        if (shareAxisByUnit)
        {
            SignalChartProjection[] own = [.. traces];
            for (int i = 0; i < traces.Length; i++)
            {
                SignalChartProjection[] group = [.. own.Where(t => t.ValueUnit == own[i].ValueUnit)];
                traces[i] = own[i] with { MinValue = group.Min(static t => t.MinValue), MaxValue = group.Max(static t => t.MaxValue) };
            }
        }

        return new MultiSignalChartProjection(
            [.. traces], segment, shared, min, max, null,
            [.. (markers ?? []).Where(m => m.Time >= min && m.Time <= max)]);
    }

    private static MultiSignalChartProjection Unavailable(ImmutableArray<SignalChartProjection> traces, ImmutableArray<int> segments, string reason) =>
        new(traces, null, segments, 0, 1, reason, []);
}
