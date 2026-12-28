using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.KeyMoments;
using OpenVehicleLab.Desktop.Cockpit;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Controls.Instruments;
using OpenVehicleLab.Desktop.Replay;

namespace OpenVehicleLab.Desktop;

public partial class ReplayMonitor : UserControl
{
    private readonly DispatcherTimer _timer = new();
    private readonly MultiTraceSelectionModel _comparison = new();
    private DiagnosticInvestigationReport? _report;
    private DiagnosticSensorCatalogRow[] _channels = [];
    private DiagnosticSensorHistoryItem[] _history = [];
    private DiagnosticSensorHistoryItem[] _samples = [];
    private SignalChartProjection? _chart;
    private bool _advancing;
    private int _segmentCount;

    /// <summary>The time the graph is centred on after a jump to a bookmark. Null shows the newest samples.</summary>
    private long? _around;
    private CockpitDashboardModel? _cockpit;

    /// <summary>The recorded time under the playhead.</summary>
    internal long? PlayheadTicks => (int)Seek.Value < _samples.Length ? _samples[(int)Seek.Value].TimestampTicks : null;

    internal Action<DiagnosticSensorCatalogRow, DiagnosticSensorHistoryItem>? Inspect { get; set; }
    internal Action? ShowFaults { get; set; }
    internal Action? LoadDemo { get; set; }
    internal Action? OpenDatabase { get; set; }
    internal Action? ImportCsv { get; set; }

    public ReplayMonitor()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => Advance();
        _comparison.Changed += (_, _) => ShowComparisonChange();
        Unloaded += (_, _) => Pause();
        IsEnabledChanged += (_, _) => Pause();
        IsVisibleChanged += (_, _) => Pause();
    }

    internal void LoadReport(DiagnosticInvestigationReport report, IReadOnlyList<DiagnosticSensorCatalogRow> rows, int faults)
    {
        Pause();
        _report = report;
        _around = null;
        _cockpit = new CockpitDashboardModel(report);
        IReadOnlyList<KeyMomentRow> moments = KeyMomentsModel.Rows(report);
        KeyMomentList.ItemsSource = moments;
        KeyMomentPanel.Visibility = moments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Bookmarks.ItemsSource = report.Bookmarks.Select(static b => new BookmarkRow(b)).ToArray();
        BookmarkPanel.Visibility = report.Bookmarks.IsEmpty ? Visibility.Collapsed : Visibility.Visible;
        Faults.Content = $"Fault codes  {faults}     /     Findings  {report.CalculatedFindings.Length}";
        _channels = rows.Where(IsReplayable)
            .OrderByDescending(r => r.ObservationCount).ThenBy(r => r.DisplayName, StringComparer.Ordinal).ToArray();
        _comparison.Follow(report.SessionId, _channels);
        ScopePanel.Follow(report.SessionId);
        if (Search.Text.Length == 0)
        {
            Filter();
        }
        else
        {
            Search.Clear();
        }
    }

    /// <summary>A value with samples of a named module. A freeze frame is not replayed.</summary>
    internal static bool IsReplayable(DiagnosticSensorCatalogRow row) =>
        row.ObservationCount > 0 && row.ServiceId != 0x02 && !row.IsAnonymousEcu;

    internal MultiTraceSelectionModel Comparison => _comparison;

    /// <summary>
    /// Replaces the pins with these signals, at most as many as can be compared, and shows the first. Returns how many were
    /// pinned.
    /// </summary>
    internal int PinSignals(IReadOnlyList<string> signalIds)
    {
        DiagnosticSensorCatalogRow[] rows =
        [
            .. signalIds.SelectMany(id => _channels.Where(c => c.SignalId == id)).Distinct().Take(MultiSignalChartProjection.MaxTraces),
        ];
        if (rows.Length == 0)
        {
            return 0;
        }

        Pause();
        Search.Clear();
        _comparison.Clear();
        foreach (DiagnosticSensorCatalogRow row in rows)
        {
            _comparison.Pin(row);
        }

        Channels.SelectedItem = rows[0];
        Channels.ScrollIntoView(rows[0]);
        return rows.Length;
    }

    internal bool TrySelectSample(DiagnosticSensorCatalogRow channel, DiagnosticSensorHistoryItem sample)
    {
        if (_report is null || !_channels.Contains(channel) || sample.ClockSegmentId is not int segment || !sample.AppendIndex.HasValue)
        {
            return false;
        }

        var window = DiagnosticSensorCatalogBuilder.BuildHistory(_report, channel)
            .Where(h => h.ClockSegmentId == segment && h.AppendIndex.HasValue)
            .OrderBy(h => h.AppendIndex).TakeLast(SignalChartProjection.MaxDisplayPoints).ToArray();
        int index = Array.IndexOf(window, sample);
        if (index < 0)
        {
            return false;
        }

        Pause();
        Search.Clear();
        Channels.SelectedItem = channel;
        Channels.ScrollIntoView(channel);
        Segments.SelectedItem = segment;
        Seek.Value = index;
        return true;
    }

    /// <summary>Moves the graph and the playhead to a marked moment.</summary>
    private void BookmarkChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Bookmarks.SelectedItem is not BookmarkRow row)
        {
            return;
        }

        Bookmarks.SelectedIndex = -1;
        SessionEventBookmark mark = row.Mark;
        if (!_history.Any(h => h.ClockSegmentId == mark.ClockSegmentId))
        {
            return;
        }

        Pause();
        GoTo(mark.ClockSegmentId, mark.TimestampTicks);
    }

    /// <summary>Centres the graph and the playhead on a recorded time of one clock segment.</summary>
    private void GoTo(int segment, long ticks)
    {
        _around = ticks;
        Segments.SelectedIndex = -1;
        Segments.SelectedItem = segment;
        if (_samples.Length > 0)
        {
            Seek.Value = Enumerable.Range(0, _samples.Length)
                .MinBy(i => Math.Abs((_samples[i].TimestampTicks ?? 0) - ticks));
        }
    }

    /// <summary>Pins the signals of a key moment and goes to its time.</summary>
    private void KeyMomentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (KeyMomentList.SelectedItem is not KeyMomentRow row || _report is null)
        {
            return;
        }

        KeyMomentList.SelectedIndex = -1;
        SessionKeyMoment moment = row.Moment;
        Pause();
        PinSignals(moment.PrimarySignalIds);
        if (!_history.Any(h => h.ClockSegmentId == moment.ClockSegmentId))
        {
            // The shown channel was not read on that clock: show one that was.
            Search.Clear();
            Channels.SelectedItem = _channels.FirstOrDefault(c => DiagnosticSensorCatalogBuilder.BuildHistory(_report, c)
                .Any(h => h.ClockSegmentId == moment.ClockSegmentId && h.AppendIndex.HasValue)) ?? Channels.SelectedItem;
        }

        if (_history.Any(h => h.ClockSegmentId == moment.ClockSegmentId))
        {
            GoTo(moment.ClockSegmentId, moment.TimestampTicks);
        }
    }

    private void PinClicked(object sender, RoutedEventArgs e)
    {
        if (Channels.SelectedItem is not DiagnosticSensorCatalogRow row)
        {
            return;
        }

        if (_comparison.IsPinned(row))
        {
            _comparison.Unpin(row);
        }
        else if (!_comparison.Pin(row))
        {
            CompareStatus.Text = _comparison.Status(row);
        }
    }

    private void ClearPinsClicked(object sender, RoutedEventArgs e) => _comparison.Clear();

    private void ShareAxisClicked(object sender, RoutedEventArgs e) => _comparison.SetShareAxisByUnit(ShareAxis.IsChecked == true);

    private void ShowComparisonChange()
    {
        ShowComparisonControls();
        Draw();
    }

    private void ShowComparisonControls()
    {
        ClearPinsButton.IsEnabled = _comparison.Pinned.Count > 0;
        if (Channels.SelectedItem is DiagnosticSensorCatalogRow row)
        {
            PinButton.Content = _comparison.IsPinned(row) ? "Unpin" : "Pin to compare";
            PinButton.IsEnabled = _comparison.IsPinned(row) || _comparison.Pinned.Count < MultiSignalChartProjection.MaxTraces;
            CompareStatus.Text = _comparison.Status(row);
        }
    }

    /// <summary>The pinned sensors on one time axis. The control draws one crosshair and one readout for all of them.</summary>
    private void DrawComparison(DiagnosticSensorCatalogRow row, int segment)
    {
        MultiSignalChartProjection many = _comparison.Build(_report!, row, segment, _around);
        Chart.Markers = [];
        Chart.SingleProjection = null;
        Chart.MultiProjection = many.UnavailableReason is null ? many : null;
        Chart.Visibility = many.UnavailableReason is null ? Visibility.Visible : Visibility.Hidden;
        Explanation.Visibility = many.UnavailableReason is null ? Visibility.Collapsed : Visibility.Visible;
        Explanation.Text = many.UnavailableReason ?? string.Empty;
        ChartTitle.Text = string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{string.Join(", ", many.Traces.Select(static t => $"{t.DisplayName} ({t.ValueUnit})"))} • Seg #{segment}");
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) => Filter();

    private void Filter()
    {
        Pause();
        string term = Search.Text.Trim();
        var matches = _channels.Where(r =>
            r.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.SourceEcu.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            r.SignalId.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        Count.Text = $"{matches.Length} of {_channels.Length}   ·   snapshots excluded";
        Channels.SelectedIndex = -1;
        Channels.ItemsSource = matches;
        if (matches.Length > 0)
        {
            Channels.SelectedIndex = 0;
            Channels.ScrollIntoView(matches[0]);
            return;
        }

        Detail.Visibility = Visibility.Collapsed;
        Welcome.Visibility = Visibility.Visible;
        bool filtered = _channels.Length > 0;
        EmptyTitle.Text = filtered ? "No matching channels" :
            _report?.SessionId is null ? "Explore a recording" : "No replayable channels";
        Hint.Text = filtered ? "Try a shorter name or clear the search." :
            "Use the synthetic OBD demo to step through readings and inspect fault codes. For snapshots and unavailable signals, open Sensors.";
        ClearSearch.Visibility = filtered ? Visibility.Visible : Visibility.Collapsed;
        EntryCards.Visibility = filtered ? Visibility.Collapsed : Visibility.Visible;
    }

    private void StartClicked(object sender, RoutedEventArgs e)
    {
        if (_channels.Length == 0)
        {
            LoadDemo?.Invoke();
            return;
        }

        Search.Clear();
        Search.Focus();
    }

    private void OpenSqliteClicked(object sender, RoutedEventArgs e) => OpenDatabase?.Invoke();

    private void ImportCsvClicked(object sender, RoutedEventArgs e) => ImportCsv?.Invoke();

    /// <summary>A recorded sample as the tile may show it. Only a valid sample puts a number on screen.</summary>
    internal static InstrumentReadingModel ReadingFor(string label, DiagnosticSensorHistoryItem sample)
    {
        InstrumentReadingModel Without(InstrumentVisualState state) => new(state, label);

        if (sample.QueryOutcomeDisplay == nameof(DiagnosticQueryOutcome.UnsupportedOperation) || sample.ValueDisplay == "(unsupported)")
        {
            return Without(InstrumentVisualState.Unsupported);
        }

        if (sample.ValidityDisplay == "Valid")
        {
            return new(InstrumentVisualState.Valid, label, sample.ValueDisplay, sample.Unit == "-" ? null : sample.Unit);
        }

        if (sample.QueryOutcomeDisplay == nameof(DiagnosticQueryOutcome.Timeout) || sample.ValidityDisplay == "Timeout")
        {
            return Without(InstrumentVisualState.Timeout);
        }

        if (sample.QueryOutcomeDisplay == nameof(DiagnosticQueryOutcome.UnverifiedApplicability) && TryReadBytes(sample.RawHex, out byte[] bytes))
        {
            return new(InstrumentVisualState.Undecoded, label, rawPayload: [.. bytes]);
        }

        return Without(sample.ValidityDisplay == "Missing" ? InstrumentVisualState.Missing : InstrumentVisualState.Error);
    }

    private static bool TryReadBytes(string hex, out byte[] bytes)
    {
        string digits = hex.Replace(" ", string.Empty, StringComparison.Ordinal);
        bool readable = digits.Length >= 2 && digits.Length % 2 == 0 && digits.All(char.IsAsciiHexDigit);
        bytes = readable ? Convert.FromHexString(digits) : [];
        return readable;
    }

    private void ChannelChanged(object sender, SelectionChangedEventArgs e)
    {
        Pause();
        _chart = null;
        _samples = [];
        Chart.Markers = [];
        if (_report is null || Channels.SelectedItem is not DiagnosticSensorCatalogRow row)
        {
            return;
        }

        Welcome.Visibility = Visibility.Collapsed;
        Detail.Visibility = Visibility.Visible;
        ChannelName.Text = $"{row.DisplayName}   /   {row.SourceEcu}";
        ShowComparisonControls();
        _history = DiagnosticSensorCatalogBuilder.BuildHistory(_report, row)
            .Where(h => h.AppendIndex.HasValue && h.ClockSegmentId.HasValue)
            .OrderBy(h => h.AppendIndex).ToArray();
        Segments.SelectedIndex = -1;
        Segments.ItemsSource = _history.Select(h => h.ClockSegmentId!.Value).Distinct().ToArray();
        if (Segments.Items.Count > 0)
        {
            Segments.SelectedIndex = 0;
        }
        else
        {
            SignalChartRenderer.Clear(Chart);
            ChartTitle.Text = string.Empty;
            Explanation.Visibility = Visibility.Visible;
            Explanation.Text = "No indexed samples with a clock segment. Inspect the Sensors tab.";
            ResetPosition();
        }
    }

    private void SegmentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_report is null || Channels.SelectedItem is not DiagnosticSensorCatalogRow row || Segments.SelectedItem is not int segment)
        {
            return;
        }

        var inSegment = _history.Where(h => h.ClockSegmentId == segment).ToArray();
        _segmentCount = inSegment.Length;
        int start = SignalChartProjection.WindowStart(
            [.. inSegment.Select(static h => h.TimestampTicks ?? 0)], SignalChartProjection.MaxDisplayPoints, _around);
        _samples = inSegment.Skip(start).Take(SignalChartProjection.MaxDisplayPoints).ToArray();
        _chart = SignalChartProjection.Build(_report, row, segment, aroundTicks: _around);
        ResetPosition();
        Draw();
    }

    private void ResetPosition()
    {
        Pause();
        Seek.Maximum = Math.Max(0, _samples.Length - 1);
        Seek.Value = 0;
        Seek.IsEnabled = Play.IsEnabled = _samples.Length > 1;
        InspectButton.IsEnabled = _samples.Length > 0;
        UpdateReading();
    }

    private void Draw()
    {
        if (_chart is null || Channels.SelectedItem is not DiagnosticSensorCatalogRow row)
        {
            return;
        }

        if (_comparison.IsComparing(row) && _chart.SelectedClockSegmentId is int segment)
        {
            DrawComparison(row, segment);
            UpdateReading();
            return;
        }

        SignalChartRenderer.Show(Chart, ChartTitle, Explanation, _chart);
        Chart.Markers =
        [
            .. _report!.Bookmarks.Where(b => b.ClockSegmentId == _chart.SelectedClockSegmentId && b.Seconds.HasValue)
                .Select(static b => (b.Seconds!.Value, b.Tag)),
        ];
        if (_chart.TimeAxisUnit == "no-time")
        {
            Explanation.Text = "This import has no reliable timestamps. Playback follows row order.";
        }
        UpdateReading();
    }

    private void UpdateReading()
    {
        int index = (int)Seek.Value;
        Previous.IsEnabled = index > 0;
        Next.IsEnabled = index + 1 < _samples.Length;
        Chart.PlayheadTimeCoordinate = null;
        ShowScopePlayhead(index);
        DiagnosticSensorHistoryItem? at = index < _samples.Length ? _samples[index] : null;
        Cockpit.Show(at is { ClockSegmentId: { } clock, TimestampTicks: { } time } ? _cockpit?.At(clock, time) : null);
        if (index >= _samples.Length)
        {
            Tile.Reading = null;
            Reading.Text = "Unavailable";
            Reading.Visibility = Visibility.Visible;
            Quality.Text = Source.Text = Position.Text = string.Empty;
            return;
        }

        var sample = _samples[index];
        Tile.Reading = ReadingFor((Channels.SelectedItem as DiagnosticSensorCatalogRow)?.DisplayName ?? "Reading", sample);
        // The tile carries a value. This line adds the recorded wording only when the tile has none.
        Reading.Text = $"{sample.ValueDisplay} {sample.Unit}";
        Reading.Visibility = Tile.Reading.FormattedValue is null ? Visibility.Visible : Visibility.Collapsed;
        Quality.Text = $"{sample.ValidityDisplay}   ·   {sample.QueryOutcomeDisplay}   {sample.FailureReason}";
        Source.Text = $"Replay   /   #{sample.AppendIndex}   ·   {sample.RelativeTimeDisplay}   ·   {sample.EcuVerificationDisplay}";
        Position.Text = $"{index + 1} / {_samples.Length}" + (_segmentCount > _samples.Length ? $" ({(_around is null ? "latest of" : "part of")} {_segmentCount})" : string.Empty);
        if (_chart is null || _chart.EmptyReason is not null)
        {
            return;
        }

        var point = _chart.SegmentRuns.SelectMany(run => run.Points).Concat(_chart.InvalidMarkers)
            .FirstOrDefault(p => p.AppendIndex == sample.AppendIndex);
        Chart.PlayheadTimeCoordinate = point?.TimeCoordinate;
    }

    private void ShowScopePlayhead(int index)
    {
        DiagnosticSensorHistoryItem? sample = index < _samples.Length ? _samples[index] : null;
        long rate = sample is null || _report is null || _report.ClockSegments.IsDefault ? 0
            : _report.ClockSegments.FirstOrDefault(s => s.SegmentId == sample.ClockSegmentId)?.TickFrequencyHz ?? 0;
        ScopePanel.ShowPlayhead(sample is { ClockSegmentId: { } segment, TimestampTicks: { } ticks } && rate > 0 ? (segment, ticks, rate) : null);
    }

    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_advancing)
        {
            Pause();
        }

        UpdateReading();
    }

    internal void Pause()
    {
        _timer.Stop();
        ShowPlayState("Play samples", "IconPlay");
    }

    private void ShowPlayState(string text, string icon)
    {
        PlayText.Text = text;
        PlayIcon.SetResourceReference(ChromeIcon.DataProperty, icon);
        AutomationProperties.SetName(Play, text);
    }

    private void TogglePlayback(object sender, RoutedEventArgs e)
    {
        if (_timer.IsEnabled)
        {
            Pause();
            return;
        }

        if (Seek.Value >= Seek.Maximum)
        {
            Seek.Value = 0;
        }

        ShowPlayState("Pause", "IconPause");
        _timer.Start();
    }

    private void Advance()
    {
        _advancing = true;
        Seek.Value++;
        _advancing = false;
        if (Seek.Value >= Seek.Maximum)
        {
            Pause();
        }
    }

    private void StepBack(object sender, RoutedEventArgs e) => Seek.Value--;
    private void StepForward(object sender, RoutedEventArgs e) => Seek.Value++;
    private void SpeedChanged(object sender, SelectionChangedEventArgs e) =>
        _timer.Interval = TimeSpan.FromMilliseconds(Speed.SelectedIndex switch { 0 => 1000, 2 => 200, _ => 500 });

    private void OpenFaults(object sender, RoutedEventArgs e) => ShowFaults?.Invoke();

    private void InspectClicked(object sender, RoutedEventArgs e)
    {
        if (Channels.SelectedItem is DiagnosticSensorCatalogRow row && _samples.Length > 0)
        {
            Inspect?.Invoke(row, _samples[(int)Seek.Value]);
        }
    }
}
