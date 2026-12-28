using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls.Charts;

namespace OpenVehicleLab.Desktop;

/// <summary>Renders a SignalChartProjection onto a WPF Canvas with separate runs, invalid X markers, and gap lines.</summary>
public static class SignalChartRenderer
{
    internal static double MapTime(SignalChartProjection chart, double width, double time) =>
        64 + ((time - chart.MinTime) / Math.Max(1e-6, chart.MaxTime - chart.MinTime) * (width - 84));

    /// <summary>Shows a projection on the chart control, with the same heading and empty wording as the canvas path.</summary>
    internal static void Show(TelemetryChartControl chart, TextBlock headerText, TextBlock emptyReasonText, SignalChartProjection projection)
    {
        string losses = projection.GapMarkers.Length > 0 || projection.InvalidMarkers.Length > 0
            ? $" • Loss gaps: {projection.GapMarkers.Length} • Invalid: {projection.InvalidMarkers.Length}"
            : string.Empty;
        headerText.Text = Heading(projection) + losses;
        if (ShowReason(chart, emptyReasonText, projection.EmptyReason))
        {
            chart.MultiProjection = null;
            chart.DualProjection = null;
            chart.SingleProjection = projection;
        }
    }

    internal static void Show(TelemetryChartControl chart, TextBlock headerText, TextBlock emptyReasonText, DualSignalChartProjection comparison)
    {
        SignalChartProjection a = comparison.Primary;
        SignalChartProjection b = comparison.Secondary;
        string segment = comparison.ClockSegmentId.HasValue ? $"Seg #{comparison.ClockSegmentId.Value} ({a.TimeAxisUnit})" : "No shared clock segment";
        headerText.Text = $"Comparison — A: {a.DisplayName} ({a.ValueUnit}) vs B: {b.DisplayName} ({b.ValueUnit}) • {segment}";
        if (ShowReason(chart, emptyReasonText, comparison.UnavailableReason))
        {
            chart.MultiProjection = null;
            chart.SingleProjection = null;
            chart.DualProjection = comparison;
        }
    }

    internal static void Clear(TelemetryChartControl chart)
    {
        chart.Visibility = Visibility.Hidden;
        chart.MultiProjection = null;
        chart.DualProjection = null;
        chart.SingleProjection = null;
        chart.PlayheadTimeCoordinate = null;
    }

    /// <summary>Returns whether there is something to plot. The reason and the chart never show on top of each other.</summary>
    private static bool ShowReason(TelemetryChartControl chart, TextBlock emptyReasonText, string? reason)
    {
        if (!string.IsNullOrWhiteSpace(reason))
        {
            emptyReasonText.Text = reason;
            emptyReasonText.Visibility = Visibility.Visible;
            Clear(chart);
            return false;
        }

        emptyReasonText.Visibility = Visibility.Collapsed;
        chart.Visibility = Visibility.Visible;
        return true;
    }

    private static string Heading(SignalChartProjection projection)
    {
        string segment = projection.SelectedClockSegmentId.HasValue
            ? $"Seg #{projection.SelectedClockSegmentId.Value} ({projection.TimeAxisUnit})"
            : "No clock segment";
        string truncated = projection.WasTruncated ? $" • Capped to latest {SignalChartProjection.MaxDisplayPoints} points" : string.Empty;
        return $"{projection.DisplayName} ({projection.ValueUnit}) • {segment}{truncated}";
    }

    public static void Render(
        Canvas canvas,
        TextBlock headerText,
        TextBlock emptyReasonText,
        SignalChartProjection projection)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(headerText);
        ArgumentNullException.ThrowIfNull(emptyReasonText);
        ArgumentNullException.ThrowIfNull(projection);

        canvas.Children.Clear();
        string legendNote = (projection.GapMarkers.Length > 0 || projection.InvalidMarkers.Length > 0)
            ? $" • Solid line: valid    /    Dashed: loss ({projection.GapMarkers.Length})    /    × Invalid ({projection.InvalidMarkers.Length})"
            : string.Empty;
        headerText.Text = Heading(projection) + legendNote;

        if (!string.IsNullOrWhiteSpace(projection.EmptyReason))
        {
            emptyReasonText.Text = projection.EmptyReason;
            emptyReasonText.Visibility = Visibility.Visible;
            return;
        }

        emptyReasonText.Visibility = Visibility.Collapsed;
        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;
        if (width < 140 || height < 80)
        {
            return;
        }

        const double padLeft = 64;
        const double padRight = 20;
        const double padTop = 14;
        const double padBottom = 26;
        double plotWidth = width - padLeft - padRight;
        double plotHeight = height - padTop - padBottom;

        double valueSpan = Math.Max(1e-6, projection.MaxValue - projection.MinValue);

        double MapX(double t) => MapTime(projection, width, t);
        double MapY(double v) => padTop + plotHeight - (((v - projection.MinValue) / valueSpan) * plotHeight);

        AddLine(canvas, "Muted", new Line { X1 = padLeft, Y1 = padTop, X2 = padLeft, Y2 = padTop + plotHeight, StrokeThickness = 1 });
        AddLine(canvas, "Muted", new Line { X1 = padLeft, Y1 = padTop + plotHeight, X2 = padLeft + plotWidth, Y2 = padTop + plotHeight, StrokeThickness = 1 });

        if (projection.MaxValue > projection.MinValue)
        {
            int divisions = plotHeight >= 180 ? 4 : 2;
            for (int step = 1; step < divisions; step++)
            {
                double value = projection.MinValue + (valueSpan * step / divisions);
                double y = MapY(value);
                AddLine(canvas, "GridLineSubtle", new Line { X1 = padLeft, X2 = padLeft + plotWidth, Y1 = y, Y2 = y });
                AddLabel(canvas, value.ToString("G5", CultureInfo.InvariantCulture), 4, y - 7);
            }

            AddLabel(canvas, projection.MaxValue.ToString("G5", CultureInfo.InvariantCulture), 4, padTop - 2);
        }

        AddLabel(canvas, projection.MinValue.ToString("G5", CultureInfo.InvariantCulture), 4, padTop + plotHeight - 14);
        AddLabel(canvas, FormatTimeLabel(projection.MinTime, projection.TimeAxisUnit), padLeft, padTop + plotHeight + 4);
        if (projection.MaxTime > projection.MinTime)
        {
            AddLabel(canvas, FormatTimeLabel(projection.MaxTime, projection.TimeAxisUnit), padLeft + plotWidth - 44, padTop + plotHeight + 4);
        }

        // Draw explicit vertical dashed amber lines for loss gaps.
        foreach (double gapTime in projection.GapMarkers)
        {
            double gx = MapX(gapTime);
            var gapLine = new Line
            {
                X1 = gx,
                Y1 = padTop,
                X2 = gx,
                Y2 = padTop + plotHeight,
                StrokeThickness = 1.5,
                StrokeDashArray = new DoubleCollection { 4, 3 },
                ToolTip = "Declared acquisition loss gap (line intentionally broken; no interpolation).",
            };
            AddLine(canvas, "GapMarker", gapLine);
        }

        // Draw contiguous valid polyline runs (never connecting across gaps or invalid samples).
        foreach (SignalChartSegmentRun run in projection.SegmentRuns)
        {
            var polyline = new Polyline { StrokeThickness = 2 };
            polyline.SetResourceReference(Shape.StrokeProperty, "Series1");
            foreach (SignalChartPoint pt in run.Points)
            {
                double x = MapX(pt.TimeCoordinate);
                double y = MapY(pt.Value);
                polyline.Points.Add(new Point(x, y));

                var marker = new Ellipse
                {
                    Width = 7,
                    Height = 7,
                    ToolTip = pt.Label,
                };
                Canvas.SetLeft(marker, x - 3.5);
                marker.SetResourceReference(Shape.FillProperty, "Series1");
                Canvas.SetTop(marker, y - 3.5);
                canvas.Children.Add(marker);
            }

            if (polyline.Points.Count >= 2)
            {
                canvas.Children.Add(polyline);
            }
        }

        // Draw explicit red X markers on the time axis for invalid/missing samples.
        double invalidY = padTop + plotHeight - 10;
        foreach (SignalChartPoint inv in projection.InvalidMarkers)
        {
            double ix = MapX(inv.TimeCoordinate);
            AddLine(canvas, "InvalidMarker", new Line { X1 = ix - 4, Y1 = invalidY - 4, X2 = ix + 4, Y2 = invalidY + 4, StrokeThickness = 2, ToolTip = inv.Label });
            AddLine(canvas, "InvalidMarker", new Line { X1 = ix - 4, Y1 = invalidY + 4, X2 = ix + 4, Y2 = invalidY - 4, StrokeThickness = 2, ToolTip = inv.Label });
        }
    }

    public static void RenderComparison(
        Canvas canvas,
        TextBlock headerText,
        TextBlock emptyReasonText,
        DualSignalChartProjection comparison)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(headerText);
        ArgumentNullException.ThrowIfNull(emptyReasonText);
        ArgumentNullException.ThrowIfNull(comparison);

        canvas.Children.Clear();
        SignalChartProjection a = comparison.Primary;
        SignalChartProjection b = comparison.Secondary;

        string segText = comparison.ClockSegmentId.HasValue
            ? $"Seg #{comparison.ClockSegmentId.Value} ({a.TimeAxisUnit})"
            : "No shared clock segment";
        headerText.Text = $"Comparison — Blue: {a.DisplayName} ({a.ValueUnit}) vs Green: {b.DisplayName} ({b.ValueUnit}) • {segText}";

        if (!string.IsNullOrWhiteSpace(comparison.UnavailableReason))
        {
            emptyReasonText.Text = comparison.UnavailableReason;
            emptyReasonText.Visibility = Visibility.Visible;
            return;
        }

        emptyReasonText.Visibility = Visibility.Collapsed;
        double width = canvas.ActualWidth;
        double height = canvas.ActualHeight;
        if (width < 180 || height < 90)
        {
            return;
        }

        const double padLeft = 64;
        const double padRight = 64;
        const double padTop = 14;
        const double padBottom = 26;
        double plotWidth = width - padLeft - padRight;
        double plotHeight = height - padTop - padBottom;

        double timeSpan = Math.Max(1e-6, comparison.SharedMaxTime - comparison.SharedMinTime);
        double minA = comparison.SharedValueAxis ? Math.Min(a.MinValue, b.MinValue) : a.MinValue;
        double maxA = comparison.SharedValueAxis ? Math.Max(a.MaxValue, b.MaxValue) : a.MaxValue;
        double minB = comparison.SharedValueAxis ? minA : b.MinValue;
        double maxB = comparison.SharedValueAxis ? maxA : b.MaxValue;
        double spanA = Math.Max(1e-6, maxA - minA);
        double spanB = Math.Max(1e-6, maxB - minB);

        double MapX(double t) => padLeft + (((t - comparison.SharedMinTime) / timeSpan) * plotWidth);
        double MapYA(double v) => padTop + plotHeight - (((v - minA) / spanA) * plotHeight);
        double MapYB(double v) => padTop + plotHeight - (((v - minB) / spanB) * plotHeight);


        AddLine(canvas, "Series1", new Line { X1 = padLeft, Y1 = padTop, X2 = padLeft, Y2 = padTop + plotHeight, StrokeThickness = 1.5 });
        AddLine(canvas, "Series2", new Line { X1 = padLeft + plotWidth, Y1 = padTop, X2 = padLeft + plotWidth, Y2 = padTop + plotHeight, StrokeThickness = 1.5 });
        AddLine(canvas, "Muted", new Line { X1 = padLeft, Y1 = padTop + plotHeight, X2 = padLeft + plotWidth, Y2 = padTop + plotHeight, StrokeThickness = 1 });

        AddLabel(canvas, $"{maxA:G4} {a.ValueUnit}", 2, padTop - 2, "Series1");
        AddLabel(canvas, $"{minA:G4}", 2, padTop + plotHeight - 14, "Series1");
        AddLabel(canvas, $"{maxB:G4} {b.ValueUnit}", padLeft + plotWidth + 4, padTop - 2, "Series2");
        AddLabel(canvas, $"{minB:G4}", padLeft + plotWidth + 4, padTop + plotHeight - 14, "Series2");
        AddLabel(canvas, FormatTimeLabel(comparison.SharedMinTime, a.TimeAxisUnit), padLeft, padTop + plotHeight + 4);
        AddLabel(canvas, FormatTimeLabel(comparison.SharedMaxTime, a.TimeAxisUnit), padLeft + plotWidth - 75, padTop + plotHeight + 4);

        foreach (double gapTime in a.GapMarkers.Concat(b.GapMarkers).Distinct())
        {
            double gx = MapX(gapTime);
            AddLine(canvas, "GapMarker", new Line
            {
                X1 = gx,
                Y1 = padTop,
                X2 = gx,
                Y2 = padTop + plotHeight,
                StrokeThickness = 1.2,
                StrokeDashArray = new DoubleCollection { 4, 3 },
            });
        }

        PlotSeries(canvas, a, "Series1", MapX, MapYA);
        PlotSeries(canvas, b, "Series2", MapX, MapYB);
    }

    private static void PlotSeries(
        Canvas canvas,
        SignalChartProjection projection,
        string brushKey,
        Func<double, double> mapX,
        Func<double, double> mapY)
    {
        foreach (SignalChartSegmentRun run in projection.SegmentRuns)
        {
            var polyline = new Polyline { StrokeThickness = 2 };
            polyline.SetResourceReference(Shape.StrokeProperty, brushKey);
            foreach (SignalChartPoint pt in run.Points)
            {
                double x = mapX(pt.TimeCoordinate);
                double y = mapY(pt.Value);
                polyline.Points.Add(new Point(x, y));

                var marker = new Ellipse { Width = 6, Height = 6, ToolTip = pt.Label };
                marker.SetResourceReference(Shape.FillProperty, brushKey);
                Canvas.SetLeft(marker, x - 3);
                Canvas.SetTop(marker, y - 3);
                canvas.Children.Add(marker);
            }

            if (polyline.Points.Count >= 2)
            {
                canvas.Children.Add(polyline);
            }
        }
    }

    private static string FormatTimeLabel(double t, string timeUnit) =>
        timeUnit.StartsWith('s')
            ? string.Create(CultureInfo.InvariantCulture, $"{t:0.###} s")
            : string.Create(CultureInfo.InvariantCulture, $"t={t:0}");

    private static void AddLine(Canvas canvas, string brushKey, Line line)
    {
        line.SetResourceReference(Shape.StrokeProperty, brushKey);
        canvas.Children.Add(line);
    }

    private static void AddLabel(Canvas canvas, string text, double left, double top, string brushKey = "Ink")
    {
        var label = new TextBlock { Text = text, FontSize = 11 };
        label.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, top);
        canvas.Children.Add(label);
    }
}
