using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Replay;

/// <summary>
/// The sensors pinned for comparison in replay. The selected sensor is drawn with them; one sensor alone is the ordinary
/// chart. Nothing is resampled: every trace keeps its own samples on one clock.
/// </summary>
public sealed class MultiTraceSelectionModel
{
    private readonly List<DiagnosticSensorCatalogRow> _pinned = [];
    private string? _recording;

    public event EventHandler? Changed;

    public IReadOnlyList<DiagnosticSensorCatalogRow> Pinned => _pinned;

    public bool ShareAxisByUnit { get; private set; }

    public bool IsPinned(DiagnosticSensorCatalogRow row) => _pinned.Exists(p => IsSame(p, row));

    /// <returns>False when four sensors are pinned already.</returns>
    public bool Pin(DiagnosticSensorCatalogRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (IsPinned(row))
        {
            return true;
        }

        if (_pinned.Count >= MultiSignalChartProjection.MaxTraces)
        {
            return false;
        }

        _pinned.Add(row);
        Announce();
        return true;
    }

    public void Unpin(DiagnosticSensorCatalogRow row)
    {
        if (_pinned.RemoveAll(p => IsSame(p, row)) > 0)
        {
            Announce();
        }
    }

    public void Clear()
    {
        if (_pinned.Count > 0)
        {
            _pinned.Clear();
            Announce();
        }
    }

    public void SetShareAxisByUnit(bool share)
    {
        if (share != ShareAxisByUnit)
        {
            ShareAxisByUnit = share;
            Announce();
        }
    }

    /// <summary>Keeps the pins while the same recording is shown again, and forgets them for another one.</summary>
    public void Follow(string? recording, IReadOnlyList<DiagnosticSensorCatalogRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        DiagnosticSensorCatalogRow[] kept = recording == _recording
            ? [.. _pinned.Select(p => rows.FirstOrDefault(r => IsSame(r, p))).OfType<DiagnosticSensorCatalogRow>()]
            : [];
        _recording = recording;
        _pinned.Clear();
        _pinned.AddRange(kept);
        Announce();
    }

    public IReadOnlyList<DiagnosticSensorCatalogRow> Traces(DiagnosticSensorCatalogRow selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (_pinned.Count == 0 || IsPinned(selected))
        {
            return _pinned.Count < 2 ? [selected] : [.. _pinned];
        }

        return _pinned.Count < MultiSignalChartProjection.MaxTraces ? [.. _pinned, selected] : [selected];
    }

    public bool IsComparing(DiagnosticSensorCatalogRow selected) => Traces(selected).Count > 1;

    /// <summary>What is pinned, and why the selected sensor is not drawn with it.</summary>
    public string Status(DiagnosticSensorCatalogRow selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (_pinned.Count == 0)
        {
            return "Pin sensors to compare up to four on one time axis.";
        }

        string pinned = "Pinned: " + string.Join(", ", _pinned.Select(static p => $"{p.DisplayName} ({p.SourceEcu})"));
        return _pinned.Count < MultiSignalChartProjection.MaxTraces || IsPinned(selected) ? pinned
            : $"{pinned}. Only {MultiSignalChartProjection.MaxTraces} can be compared: the selected sensor is shown on its own.";
    }

    /// <summary>The comparison on this clock segment, or why there is none. It never moves to another clock by itself.</summary>
    public MultiSignalChartProjection Build(
        DiagnosticInvestigationReport report, DiagnosticSensorCatalogRow selected, int clockSegmentId, long? aroundTicks = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        ChartMarker[] marks =
        [
            .. report.Bookmarks.Where(b => b.ClockSegmentId == clockSegmentId && b.Seconds.HasValue)
                .Select(static b => new ChartMarker(b.Seconds!.Value, b.Tag)),
        ];
        MultiSignalChartProjection chart = MultiSignalChartProjection.Build(
            report, Traces(selected), clockSegmentId, ShareAxisByUnit, marks, aroundTicks);
        return chart.UnavailableReason is null && chart.ClockSegmentId != clockSegmentId
            ? chart with
            {
                UnavailableReason = string.Create(CultureInfo.InvariantCulture,
                    $"Not every one of these sensors was recorded on clock segment {clockSegmentId}. Choose another segment or unpin one."),
                Markers = [],
            }
            : chart;
    }

    // The same channel of the same module, also in a newly built catalogue.
    private static bool IsSame(DiagnosticSensorCatalogRow a, DiagnosticSensorCatalogRow b) =>
        a.ServiceId == b.ServiceId && a.SignalId == b.SignalId && a.SourceEcu == b.SourceEcu;

    private void Announce() => Changed?.Invoke(this, EventArgs.Empty);
}
