using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Trends;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Trends;

/// <summary>
/// The saved recordings of one car over time, as numbers for the chart. Recordings are read on a worker thread. Use it from
/// one thread.
/// </summary>
internal sealed class TrendsViewModel
{
    /// <summary>The newest recordings that are read. More would take long.</summary>
    public const int MaxSessions = 60;

    private const string NoValue = "--";

    private readonly Dictionary<string, SessionReference> _references = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loading;
    private VehicleTrendReport? _report;
    private TrendMetricChoice _choice = TrendMetricChoice.All[0];
    private int _unopened;
    private long _generation;

    public IReadOnlyList<TrendChartPoint> Points { get; private set; } = [];

    public IReadOnlyList<TrendChartPin> Pins { get; private set; } = [];

    public string EarliestText { get; private set; } = NoValue;

    public string LatestText { get; private set; } = NoValue;

    public string CountText { get; private set; } = NoValue;

    public string ExcludedText { get; private set; } = string.Empty;

    public string NoteText { get; private set; } = string.Empty;

    public string StatusText { get; private set; } = "Name the car and save recordings to see them over months.";

    public string LowText { get; private set; } = string.Empty;

    public string HighText { get; private set; } = string.Empty;

    public string FirstDateText { get; private set; } = string.Empty;

    public string LastDateText { get; private set; } = string.Empty;

    public string ChoiceName => _choice.Name;

    public SessionReference? SessionFor(string sessionId) => _references.GetValueOrDefault(sessionId);

    public void Select(string name)
    {
        _choice = TrendMetricChoice.All.First(c => c.Name.StartsWith(name, StringComparison.Ordinal));
        Project();
    }

    /// <summary>Forgets what is shown, for example because another car was chosen.</summary>
    public void Clear(string status)
    {
        _generation++;
        _loading?.Cancel();
        _report = null;
        _unopened = 0;
        _references.Clear();
        StatusText = status;
        Project();
    }

    /// <param name="vehicleKey">Local name of the car.</param>
    /// <param name="garageSlot">The label of this car, or null when the person uses none.</param>
    /// <param name="preferredOrigin">Kind of data of the open recording. Without one, the kind of the newest recording.</param>
    public async Task LoadAsync(
        IReadOnlyList<VehicleHistoryEntry> history,
        string vehicleKey,
        string? garageSlot,
        EvidenceOrigin? preferredOrigin,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> open,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(open);
        Clear("Reading the saved recordings...");
        long generation = _generation;
        _loading?.Dispose();
        var stop = _loading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = stop.Token;
        try
        {
            var (report, references, unopened) = await Task.Run(
                () => ReadAsync(history, vehicleKey, garageSlot, preferredOrigin, open, token), token).ConfigureAwait(true);
            if (generation != _generation)
            {
                return;
            }

            _report = report;
            _unopened = unopened;
            foreach ((string id, SessionReference reference) in references)
            {
                _references[id] = reference;
            }

            StatusText = report is null ? "No saved recording of this car can be shown."
                : $"{(report.Origin == EvidenceOrigin.Synthetic ? "Simulator (synthetic)" : "Real car")} recordings. Click a point to open its recording.";
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            if (generation != _generation)
            {
                return;
            }

            StatusText = $"The trends could not be made: {ex.Message}";
        }

        Project();
    }

    private static async Task<(VehicleTrendReport? Report, List<(string, SessionReference)> References, int Unopened)> ReadAsync(
        IReadOnlyList<VehicleHistoryEntry> history,
        string vehicleKey,
        string? garageSlot,
        EvidenceOrigin? preferredOrigin,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> open,
        CancellationToken cancellationToken)
    {
        var seen = new HashSet<SessionReference>(SessionReference.IdentityComparer);
        var sessions = new List<BaselineSessionSnapshot>();
        var references = new List<(string, SessionReference)>();
        int unopened = 0;
        foreach (VehicleHistoryEntry entry in history
            .Where(e => string.Equals(e.VehicleProfileId, vehicleKey, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(e.SessionId) && !string.IsNullOrWhiteSpace(e.WorkspaceRoot)
                && SessionReference.IsValidSessionId(e.SessionId!))
            // An entry with a car label wins over another entry of the same recording.
            .OrderByDescending(static e => e.RecordedTimestampUtc ?? e.CreatedUtc, StringComparer.Ordinal)
            .ThenBy(static e => e.GarageSlotId is null))
        {
            var reference = new SessionReference(entry.WorkspaceRoot!, entry.SessionId!);
            if (!seen.Add(reference))
            {
                continue;
            }

            if (seen.Count > MaxSessions)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                LoadedDiagnosticSession loaded = await open(reference, cancellationToken).ConfigureAwait(false);
                sessions.Add(BaselineModel.Snapshot(loaded, entry.VehicleProfileId, isHealthy: false, entry.ReferenceCategory, entry.GarageSlotId));
                references.Add((loaded.SessionId, reference));
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                unopened++;
            }
        }

        EvidenceOrigin origin = preferredOrigin is EvidenceOrigin.Synthetic or EvidenceOrigin.Physical
            ? preferredOrigin.Value
            : sessions.OrderByDescending(static s => s.RecordedUtc).Select(static s => s.EvidenceOrigin).FirstOrDefault();
        VehicleTrendReport report = VehicleTrendBuilder.Build([.. sessions], [.. history], vehicleKey, garageSlot, origin);
        return (report, references, unopened);
    }

    private void Project()
    {
        var series = _report is null ? [] : _report.Series.Where(s => _choice.Metrics.Contains(s.Metric)).ToList();
        var values = series.SelectMany(s => s.Points.Select(p => (Series: s, Point: p)))
            .OrderBy(static v => v.Point.RecordedUtc).ThenBy(static v => Line(v.Series.Metric, v.Point.SubLabel), StringComparer.Ordinal)
            .ToList();
        ImmutableArray<TrendRepairMarker> marks = _report?.RepairMarkers ?? [];
        var times = values.Select(static v => v.Point.RecordedUtc).Concat(marks.Select(static m => m.DateUtc)).ToList();
        DateTimeOffset first = times.Count == 0 ? default : times.Min();
        double span = times.Count == 0 ? 0 : (times.Max() - first).TotalSeconds;
        double X(DateTimeOffset at) => span > 0 ? (at - first).TotalSeconds / span : 0.5;
        decimal low = values.Count == 0 ? 0 : values.Min(static v => v.Point.Value);
        decimal high = values.Count == 0 ? 0 : values.Max(static v => v.Point.Value);
        double Y(decimal value) => high > low ? (double)((value - low) / (high - low)) : 0.5;

        Points = [.. values.Select(v =>
        {
            string line = Line(v.Series.Metric, v.Point.SubLabel);
            return new TrendChartPoint(X(v.Point.RecordedUtc), Y(v.Point.Value), v.Point.SessionId, line,
                $"{v.Point.SessionId}, {Day(v.Point.RecordedUtc)}{Environment.NewLine}{line}: {Amount(v.Point)}{(v.Point.IsPartialSession ? " (part of the recording only)" : string.Empty)}",
                v.Point.IsPartialSession);
        })];
        Pins = [.. marks.Select(m => new TrendChartPin(X(m.DateUtc), $"{Day(m.DateUtc)} {m.Label}"))];
        var lines = values.GroupBy(static v => Line(v.Series.Metric, v.Point.SubLabel)).OrderBy(static g => g.Key, StringComparer.Ordinal).ToList();
        string Cards(bool latest) => lines.Count == 0 ? NoValue : string.Join(Environment.NewLine, lines.Select(g =>
        {
            TrendPoint point = latest ? g.Last().Point : g.First().Point;
            return $"{g.Key}: {Amount(point)} on {Day(point.RecordedUtc)}";
        }));
        EarliestText = Cards(latest: false);
        LatestText = Cards(latest: true);
        CountText = _report?.SessionCount.ToString(CultureInfo.InvariantCulture) ?? NoValue;
        LowText = values.Count == 0 ? string.Empty : Number(low);
        HighText = values.Count == 0 || high == low ? string.Empty : Number(high);
        FirstDateText = times.Count == 0 ? string.Empty : Day(first);
        LastDateText = span > 0 ? Day(times.Max()) : string.Empty;

        var excluded = new List<string>();
        if (_unopened > 0)
        {
            excluded.Add(string.Create(CultureInfo.InvariantCulture, $"{_unopened} recording{(_unopened == 1 ? string.Empty : "s")} could not be opened."));
        }

        if (_report is { ExcludedSessionsNote.Length: > 0 })
        {
            excluded.Add(_report.ExcludedSessionsNote);
        }

        ExcludedText = string.Join(" ", excluded);
        NoteText = string.Join(Environment.NewLine, series.Select(static s => string.Create(CultureInfo.InvariantCulture,
            $"{s.Title}: {s.SummaryNote}{(s.MissingSessionsCount > 0 ? $" {s.MissingSessionsCount} recording(s) without this value are left out." : string.Empty)}")));
    }

    private static string Line(TrendMetricKind metric, string subLabel)
    {
        string name = metric switch
        {
            TrendMetricKind.CylinderMisfireTotal => "All cylinders",
            TrendMetricKind.FuelTrimBank1Median => "Bank 1",
            TrendMetricKind.FuelTrimBank2Median => "Bank 2",
            _ => string.Empty,
        };
        string joined = string.Join(' ', new[] { name, subLabel }.Where(static p => p.Length > 0));
        return joined.Length > 0 ? joined : "Value";
    }

    private static string Amount(TrendPoint point) => $"{Number(point.Value)} {point.Unit}";

    private static string Number(decimal value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string Day(DateTimeOffset at) => at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
