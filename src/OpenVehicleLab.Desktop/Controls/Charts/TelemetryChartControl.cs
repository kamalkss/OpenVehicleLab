using System.Collections.Immutable;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>
/// Telemetry chart drawn with two <see cref="DrawingVisual"/> layers: the series, redrawn only when the data, size
/// or theme changes, and a light overlay for the crosshair, readout, playhead and focus ring.
/// </summary>
internal sealed class TelemetryChartControl : FrameworkElement
{
    public static readonly DependencyProperty SingleProjectionProperty = DependencyProperty.Register(
        nameof(SingleProjection), typeof(SignalChartProjection), typeof(TelemetryChartControl),
        new PropertyMetadata(null, static (sender, _) => ((TelemetryChartControl)sender).Rebuild()));

    public static readonly DependencyProperty DualProjectionProperty = DependencyProperty.Register(
        nameof(DualProjection), typeof(DualSignalChartProjection), typeof(TelemetryChartControl),
        new PropertyMetadata(null, static (sender, _) => ((TelemetryChartControl)sender).Rebuild()));

    public static readonly DependencyProperty MultiProjectionProperty = DependencyProperty.Register(
        nameof(MultiProjection), typeof(MultiSignalChartProjection), typeof(TelemetryChartControl),
        new PropertyMetadata(null, static (sender, _) => ((TelemetryChartControl)sender).Rebuild()));

    public static readonly DependencyProperty PlayheadTimeCoordinateProperty = DependencyProperty.Register(
        nameof(PlayheadTimeCoordinate), typeof(double?), typeof(TelemetryChartControl),
        new PropertyMetadata(null, static (sender, _) => ((TelemetryChartControl)sender).DrawOverlay()));

    // One property per theme token: a resource reference on each makes a theme switch redraw the chart.
    private static readonly DependencyProperty[] TokenProperties =
    [
        .. new[] { "Surface", "GridLineSubtle", "Muted", "Ink", "Series1", "Series2", "GapMarker", "InvalidMarker", "SurfaceElevated", "ControlLine", "Focus", "Series3", "Series4" }
            .Select(static token => DependencyProperty.Register(
                "Token" + token, typeof(Brush), typeof(TelemetryChartControl),
                new PropertyMetadata(Brushes.Transparent, static (sender, _) => ((TelemetryChartControl)sender).InvalidateVisual()))),
    ];

    private readonly DrawingVisual _series = new();
    private readonly DrawingVisual _overlay = new();
    private bool _inspectedByMouse;
    private double? _cursorTime;

    public TelemetryChartControl()
    {
        AddVisualChild(_series);
        AddVisualChild(_overlay);
        Focusable = true;
        FocusVisualStyle = null; // the overlay draws its own ring
        ClipToBounds = true;
        foreach (DependencyProperty property in TokenProperties)
        {
            SetResourceReference(property, property.Name["Token".Length..]);
        }

        AutomationProperties.SetLiveSetting(this, AutomationLiveSetting.Polite);
        Rebuild();
    }

    public event EventHandler<ChartInspectionChangedEventArgs>? InspectedPointChanged;

    public SignalChartProjection? SingleProjection
    {
        get => (SignalChartProjection?)GetValue(SingleProjectionProperty);
        set => SetValue(SingleProjectionProperty, value);
    }

    /// <summary>Takes precedence over <see cref="SingleProjection"/> while set.</summary>
    public DualSignalChartProjection? DualProjection
    {
        get => (DualSignalChartProjection?)GetValue(DualProjectionProperty);
        set => SetValue(DualProjectionProperty, value);
    }

    /// <summary>Up to four traces. Takes precedence over the other two while set.</summary>
    public MultiSignalChartProjection? MultiProjection
    {
        get => (MultiSignalChartProjection?)GetValue(MultiProjectionProperty);
        set => SetValue(MultiProjectionProperty, value);
    }

    /// <summary>A time on the projection's axis. Outside the plotted range, nothing is drawn.</summary>
    public double? PlayheadTimeCoordinate
    {
        get => (double?)GetValue(PlayheadTimeCoordinateProperty);
        set => SetValue(PlayheadTimeCoordinateProperty, value);
    }

    /// <summary>Marked moments on the projection's time axis. Outside the plotted range they are not drawn.</summary>
    internal ImmutableArray<(double Time, string Label)> Markers
    {
        get => _markers;
        set
        {
            _markers = value;
            InvalidateVisual();
        }
    }

    private ImmutableArray<(double Time, string Label)> _markers = [];

    internal TelemetryChartData Data { get; private set; } = TelemetryChartData.From(null, null);

    internal TelemetryChartLayout Plot => TelemetryChartLayout.For(Data, RenderSize);

    internal string? Message => Data.Message;

    internal TelemetryChartSample? Inspected { get; private set; }

    internal string? ReadoutText { get; private set; }

    internal Rect? ReadoutBounds { get; private set; }

    internal int StaticRenderCount { get; private set; }

    internal DrawingGroup? StaticDrawing => _series.Drawing;

    internal DrawingGroup? OverlayDrawing => _overlay.Drawing;

    protected override int VisualChildrenCount => 2;

    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => _series,
        1 => _overlay,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? 400 : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? 120 : availableSize.Height);

    protected override void OnRender(DrawingContext drawingContext)
    {
        using (DrawingContext dc = _series.RenderOpen())
        {
            Painter().DrawChart(dc, Data, Plot, RenderSize);
            Painter().DrawMarkers(dc, Plot, [.. _markers.IsDefault ? [] : _markers, .. Data.Markers]);
        }

        StaticRenderCount++;
        DrawOverlay();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateVisual();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnMouseMove(e);
        InspectAt(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_inspectedByMouse)
        {
            ClearInspection();
        }
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        base.OnKeyDown(e);
        e.Handled |= HandleKey(e.Key);
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        DrawOverlay();
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        DrawOverlay();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new TelemetryChartAutomationPeer(this);

    /// <summary>Inspects the recorded sample nearest the cursor, when the cursor is over the plot.</summary>
    internal void InspectAt(Point cursor)
    {
        TelemetryChartLayout plot = Plot;
        if (plot.Area.IsEmpty || !plot.Area.Contains(cursor))
        {
            return;
        }

        _inspectedByMouse = true;
        _cursorTime = plot.TimeAt(cursor.X);
        Inspect(Data.Nearest(cursor, plot));
    }

    /// <summary>Left and Right step through the samples, Escape clears. Returns whether the key was used.</summary>
    internal bool HandleKey(Key key)
    {
        if (key == Key.Escape && Inspected is not null)
        {
            ClearInspection();
            return true;
        }

        if (key is not (Key.Left or Key.Right) || Data.Samples.IsEmpty)
        {
            return false;
        }

        int step = key == Key.Right ? 1 : -1;
        int current = Inspected is null ? -1 : Data.Samples.IndexOf(Inspected);
        int next = current < 0
            ? (step > 0 ? 0 : Data.Samples.Length - 1)
            : Math.Clamp(current + step, 0, Data.Samples.Length - 1);
        _inspectedByMouse = false;
        _cursorTime = null;
        Inspect(Data.Samples[next]);
        return true;
    }

    private void Rebuild()
    {
        // The old samples no longer exist, so inspection cannot survive new data.
        ClearInspection();
        Data = TelemetryChartData.From(SingleProjection, DualProjection, MultiProjection);
        Announce();
        InvalidateVisual();
    }

    private void ClearInspection()
    {
        _inspectedByMouse = false;
        _cursorTime = null;
        Inspect(null);
    }

    private void Inspect(TelemetryChartSample? sample)
    {
        bool changed = !ReferenceEquals(Inspected, sample);
        Inspected = sample;
        ReadoutText = sample is null ? null : Describe(sample);
        DrawOverlay();
        if (changed)
        {
            Announce();
            InspectedPointChanged?.Invoke(this, new ChartInspectionChangedEventArgs(sample));
        }
    }

    /// <summary>The recorded label verbatim, so the readout never reformats or invents a value.</summary>
    private string Describe(TelemetryChartSample sample)
    {
        if (Data.AllTraces)
        {
            return DescribeEveryTrace(sample.Point.TimeCoordinate);
        }

        string series = Data.Series.Length > 1 ? $"{TelemetryChartData.Letter(sample.SeriesIndex)}: " : string.Empty;
        string text = series + Data.Series[sample.SeriesIndex].Name + "\n" + sample.Point.Label.Replace(" | ", "\n", StringComparison.Ordinal);
        return _cursorTime is double time && Data.IsInGap(time)
            ? text + "\nCursor is in a declared loss gap: nothing was recorded there. Nearest recorded sample shown."
            : text;
    }

    /// <summary>One row per trace at the inspected time: its nearest recorded sample, with that sample's own time when it differs.</summary>
    private string DescribeEveryTrace(double time)
    {
        var text = new StringBuilder("At ").Append(TelemetryChartPainter.TimeLabel(time, Data.TimeUnit));
        for (int i = 0; i < Data.Series.Length; i++)
        {
            text.Append('\n').Append(TelemetryChartData.Letter(i)).Append(": ").Append(Data.Series[i].Name).Append(": ");
            if (Data.IsInGap(i, time) || Data.SampleAt(i, time) is not { } shown)
            {
                text.Append(Data.IsInGap(i, time) ? "no data (loss)" : "no data here");
                continue;
            }

            if (shown.IsValid)
            {
                // The value as the projection wrote it: the last part of the label, without the record number.
                string value = shown.Point.Label.Split(" | ")[^1];
                int append = value.IndexOf(" (append=", StringComparison.Ordinal);
                text.Append(append < 0 ? value : value[..append]);
            }
            else
            {
                text.Append("invalid or missing");
            }

            if (shown.Point.TimeCoordinate != time)
            {
                text.Append(" (recorded at ").Append(TelemetryChartPainter.TimeLabel(shown.Point.TimeCoordinate, Data.TimeUnit)).Append(')');
            }
        }

        return text.ToString();
    }

    private void Announce()
    {
        string name = ReadoutText?.Replace("\n", ", ", StringComparison.Ordinal)
            ?? (Data.Message is string message
                ? $"Telemetry chart. {message}"
                : $"Telemetry chart of {string.Join(" and ", Data.Series.Select(static s => s.Name))}. Left and Right arrows inspect samples.");
        AutomationProperties.SetName(this, name);
        UIElementAutomationPeer.FromElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private TelemetryChartPainter Painter()
    {
        Brush[] brushes = [.. TokenProperties.Select(property => (Brush)GetValue(property))];
        var theme = new TelemetryChartTheme(
            brushes[0], brushes[1], brushes[2], brushes[3], brushes[4], brushes[5], brushes[6], brushes[7], brushes[8], brushes[9], brushes[10],
            brushes[11], brushes[12]);
        return new TelemetryChartPainter(theme, VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    private void DrawOverlay()
    {
        using DrawingContext dc = _overlay.RenderOpen();
        ReadoutBounds = Painter().DrawOverlay(dc, Data, Plot, RenderSize, PlayheadTimeCoordinate, Inspected, ReadoutText, IsKeyboardFocused);
    }
}
