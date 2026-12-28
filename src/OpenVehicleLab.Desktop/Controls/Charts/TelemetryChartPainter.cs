using System.Globalization;
using System.Windows;
using System.Windows.Media;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>
/// Draws the chart into drawing contexts. Series A is a solid line with round dots, B dashed with hollow squares, C
/// dotted with hollow triangles and D dash-dotted with hollow diamonds, so they differ without colour. Every brush, pen and stream geometry handed over is frozen.
/// </summary>
internal sealed class TelemetryChartPainter(TelemetryChartTheme theme, double pixelsPerDip)
{
    private static readonly Typeface TextFace = new("Segoe UI");
    private static readonly Typeface TabularFace = new("Cascadia Mono, Consolas");

    public void DrawChart(DrawingContext dc, TelemetryChartData data, TelemetryChartLayout layout, Size size)
    {
        // The surface also makes the whole element answer the mouse.
        dc.DrawRectangle(theme.Surface, null, new Rect(size));
        if (data.Message is string message)
        {
            FormattedText text = Text(message, 12, theme.Axis, Math.Max(20, size.Width - 24), Math.Max(16, size.Height - 8));
            text.TextAlignment = TextAlignment.Center;
            dc.DrawText(text, new Point(12, Math.Max(4, (size.Height - text.Height) / 2)));
            return;
        }

        if (layout.Area.IsEmpty)
        {
            return;
        }

        DrawLegend(dc, data, size);
        DrawGapBands(dc, data, layout);
        DrawAxes(dc, data, layout);
        for (int i = 0; i < data.Series.Length; i++)
        {
            DrawSeries(dc, data.Series[i], i, layout);
        }
    }

    /// <summary>Playhead, crosshair, readout card and focus ring. Returns the card's bounds when one was drawn.</summary>
    /// <summary>A thin dashed line for each marked moment.</summary>
    public void DrawMarkers(DrawingContext dc, TelemetryChartLayout layout, IReadOnlyList<(double Time, string Label)> markers)
    {
        if (layout.Area.IsEmpty)
        {
            return;
        }

        var pen = new Pen(theme.Axis, 1) { DashStyle = DashStyles.Dash };
        foreach ((double time, _) in markers)
        {
            if (time >= layout.MinTime && time <= layout.MaxTime)
            {
                double x = layout.MapX(time);
                dc.DrawLine(pen, new Point(x, layout.Area.Top), new Point(x, layout.Area.Bottom));
            }
        }
    }

    public Rect? DrawOverlay(
        DrawingContext dc,
        TelemetryChartData data,
        TelemetryChartLayout layout,
        Size size,
        double? playhead,
        TelemetryChartSample? inspected,
        string? readout,
        bool focused)
    {
        if (focused)
        {
            dc.DrawRectangle(null, Pen(theme.Focus, 2), new Rect(1, 1, Math.Max(0, size.Width - 2), Math.Max(0, size.Height - 2)));
        }

        if (layout.Area.IsEmpty)
        {
            return null;
        }

        Rect area = layout.Area;
        if (playhead is double time && time >= layout.MinTime && time <= layout.MaxTime)
        {
            double x = layout.MapX(time);
            dc.DrawLine(Pen(theme.Ink, 1.5), new Point(x, area.Top), new Point(x, area.Bottom));
        }

        if (inspected is null || readout is null)
        {
            return null;
        }

        Point at = layout.Locate(data, inspected);
        if (data.AllTraces)
        {
            // One ring on each trace's sample for this time.
            for (int i = 0; i < data.Series.Length; i++)
            {
                if (data.SampleAt(i, inspected.Point.TimeCoordinate) is { } other && !data.IsInGap(i, inspected.Point.TimeCoordinate))
                {
                    dc.DrawEllipse(null, Pen(theme.Series(i), 1.5), layout.Locate(data, other), 5, 5);
                }
            }
        }

        Pen cross = Pen(theme.Axis, 1, new DashStyle([2, 2], 0));
        dc.DrawLine(cross, new Point(at.X, area.Top), new Point(at.X, area.Bottom));
        dc.DrawLine(cross, new Point(area.Left, at.Y), new Point(area.Right, at.Y));
        dc.DrawEllipse(null, Pen(theme.Ink, 1.5), at, 6, 6);
        return DrawReadout(dc, readout, at, area);
    }

    private Rect DrawReadout(DrawingContext dc, string readout, Point at, Rect area)
    {
        const double margin = 2;
        const double padding = 6;
        double widest = Math.Max(1, Math.Min(340, area.Width - (2 * (margin + padding))));
        double tallest = Math.Max(12, area.Height - (2 * (margin + padding)));
        FormattedText text = Text(readout, 11, theme.Ink, widest, tallest, TabularFace);
        double width = Math.Min(area.Width - (2 * margin), Math.Ceiling(text.Width) + (2 * padding));
        double height = Math.Min(area.Height - (2 * margin), Math.Ceiling(text.Height) + (2 * padding));

        // Right of the sample, or left of it when that would leave the plot; then held inside the plot.
        double left = at.X + 12 + width <= area.Right - margin ? at.X + 12 : at.X - 12 - width;
        left = Math.Clamp(left, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - width));
        var card = new Rect(left, area.Top + margin, width, height);
        dc.DrawRoundedRectangle(theme.Card, Pen(theme.CardLine, 1), card, 5, 5);
        dc.DrawText(text, new Point(card.Left + padding, card.Top + padding));
        return card;
    }

    private void DrawLegend(DrawingContext dc, TelemetryChartData data, Size size)
    {
        double y = 4;
        for (int i = 0; i < data.Series.Length; i++, y += 16)
        {
            TelemetryChartSeries series = data.Series[i];
            dc.DrawLine(LinePen(i), new Point(8, y + 8), new Point(34, y + 8));
            DrawMarkers(dc, [new Point(21, y + 8)], i);
            string prefix = data.Series.Length > 1 ? $"{TelemetryChartData.Letter(i)}: " : string.Empty;
            // With more than two scales only two axes fit, so each trace also names its own range.
            string range = data.Series.Length > 2 && !data.SharedValueAxis
                ? string.Create(CultureInfo.InvariantCulture, $"  {series.MinValue:G5} to {series.MaxValue:G5}")
                : string.Empty;
            dc.DrawText(Text($"{prefix}{series.Name} ({series.Unit}){range}", 11, theme.Ink, Math.Max(20, size.Width - 48), 16), new Point(40, y));
        }

        var notes = new List<string>();
        if (data.Series.Any(static s => s.Gaps.Length > 0))
        {
            notes.Add("Shaded: loss, no data");
        }

        if (data.Series.Any(static s => s.Invalid.Length > 0))
        {
            notes.Add("× invalid/missing");
        }

        if (data.WasTruncated)
        {
            notes.Add($"Latest {SignalChartProjection.MaxDisplayPoints} samples only");
        }

        if (notes.Count > 0)
        {
            dc.DrawText(Text(string.Join("   •   ", notes), 11, theme.Axis, Math.Max(20, size.Width - 16), 16), new Point(8, y));
        }
    }

    private void DrawGapBands(DrawingContext dc, TelemetryChartData data, TelemetryChartLayout layout)
    {
        var shade = theme.Gap.Clone();
        shade.Opacity = 0.14;
        shade.Freeze();
        Pen edge = Pen(theme.Gap, 1.5, new DashStyle([4, 3], 0));
        Rect area = layout.Area;
        foreach (TelemetryChartGap gap in data.Series.SelectMany(static s => s.Gaps).Distinct())
        {
            double start = layout.MapX(gap.Start);
            dc.DrawRectangle(shade, null, new Rect(start, area.Top, Math.Max(0, layout.MapX(gap.End) - start), area.Height));
            double x = layout.MapX(gap.Time);
            dc.DrawLine(edge, new Point(x, area.Top), new Point(x, area.Bottom));
        }
    }

    private void DrawAxes(DrawingContext dc, TelemetryChartData data, TelemetryChartLayout layout)
    {
        Rect area = layout.Area;
        Pen axis = Pen(theme.Axis, 1);
        Pen grid = Pen(theme.Grid, 1);
        int divisions = area.Height >= 180 ? 4 : 2;
        bool twoAxes = !data.SharedValueAxis && data.Series.Length > 1;
        // The right axis belongs to the first trace whose scale differs from the left one.
        int right = Math.Max(1, data.Series.AsEnumerable().Skip(1)
            .Select(s => s.MinValue != data.Series[0].MinValue || s.MaxValue != data.Series[0].MaxValue).ToList().IndexOf(true) + 1);
        for (int step = 0; step <= divisions; step++)
        {
            double y = area.Bottom - (area.Height * step / divisions);
            if (step > 0)
            {
                dc.DrawLine(grid, new Point(area.Left, y), new Point(area.Right, y));
            }

            ValueLabel(dc, data.Series[0], step, divisions, 4, y, twoAxes ? theme.SeriesA : theme.Axis);
            if (twoAxes)
            {
                ValueLabel(dc, data.Series[right], step, divisions, area.Right + 4, y, theme.Series(right));
            }
        }

        dc.DrawLine(axis, area.BottomLeft, area.BottomRight);
        dc.DrawLine(axis, area.TopLeft, area.BottomLeft);
        if (twoAxes)
        {
            dc.DrawLine(axis, area.TopRight, area.BottomRight);
        }

        dc.DrawText(Text(TimeLabel(data.MinTime, data.TimeUnit), 11, theme.Axis), new Point(area.Left, area.Bottom + 4));
        FormattedText last = Text(TimeLabel(data.MaxTime, data.TimeUnit), 11, theme.Axis);
        dc.DrawText(last, new Point(area.Right - last.Width, area.Bottom + 4));
    }

    private void ValueLabel(DrawingContext dc, TelemetryChartSeries series, int step, int divisions, double x, double y, Brush brush)
    {
        double value = series.MinValue + ((series.MaxValue - series.MinValue) * step / divisions);
        FormattedText text = Text(value.ToString("G5", CultureInfo.InvariantCulture), 11, brush, 58, 16, TabularFace);
        dc.DrawText(text, new Point(x, y - (text.Height / 2)));
    }

    private void DrawSeries(DrawingContext dc, TelemetryChartSeries series, int index, TelemetryChartLayout layout)
    {
        var lines = new StreamGeometry();
        var points = new List<Point>();
        using (StreamGeometryContext context = lines.Open())
        {
            foreach (var polyline in series.Polylines)
            {
                Point[] mapped = [.. polyline.Select(p => new Point(layout.MapX(p.TimeCoordinate), layout.MapY(series, p.Value)))];
                points.AddRange(mapped);
                if (mapped.Length > 1)
                {
                    context.BeginFigure(mapped[0], isFilled: false, isClosed: false);
                    context.PolyLineTo(mapped[1..], isStroked: true, isSmoothJoin: false);
                }
            }
        }

        lines.Freeze();
        dc.DrawGeometry(null, LinePen(index), lines);
        DrawMarkers(dc, points, index);
        DrawInvalid(dc, series, index, layout);
    }

    private void DrawMarkers(DrawingContext dc, IReadOnlyList<Point> points, int index)
    {
        const double r = 3.5;
        var markers = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (StreamGeometryContext context = markers.Open())
        {
            foreach (Point p in points)
            {
                if (index == 2)
                {
                    context.BeginFigure(new Point(p.X, p.Y - r - 1), isFilled: true, isClosed: true);
                    context.PolyLineTo([new Point(p.X + r + 1, p.Y + r), new Point(p.X - r - 1, p.Y + r)], true, false);
                }
                else if (index == 3)
                {
                    context.BeginFigure(new Point(p.X, p.Y - r - 1), isFilled: true, isClosed: true);
                    context.PolyLineTo([new Point(p.X + r + 1, p.Y), new Point(p.X, p.Y + r + 1), new Point(p.X - r - 1, p.Y)], true, false);
                }
                else if (index == 0)
                {
                    context.BeginFigure(new Point(p.X - r, p.Y), isFilled: true, isClosed: true);
                    context.ArcTo(new Point(p.X + r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                    context.ArcTo(new Point(p.X - r, p.Y), new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
                }
                else
                {
                    context.BeginFigure(new Point(p.X - r, p.Y - r), isFilled: true, isClosed: true);
                    context.PolyLineTo([new Point(p.X + r, p.Y - r), new Point(p.X + r, p.Y + r), new Point(p.X - r, p.Y + r)], true, false);
                }
            }
        }

        markers.Freeze();
        dc.DrawGeometry(index == 0 ? theme.SeriesA : theme.Surface, index == 0 ? null : Pen(theme.Series(index), 1.5), markers);
    }

    /// <summary>A red × on the invalid row; series B's is boxed to tell the two apart.</summary>
    private void DrawInvalid(DrawingContext dc, TelemetryChartSeries series, int index, TelemetryChartLayout layout)
    {
        Pen pen = Pen(theme.Invalid, 1.8);
        foreach (SignalChartPoint point in series.Invalid)
        {
            double x = layout.MapX(point.TimeCoordinate);
            double y = layout.InvalidRow(index);
            dc.DrawLine(pen, new Point(x - 4, y - 4), new Point(x + 4, y + 4));
            dc.DrawLine(pen, new Point(x - 4, y + 4), new Point(x + 4, y - 4));
            if (index > 0)
            {
                dc.DrawRectangle(null, Pen(theme.Invalid, 1), new Rect(x - 6, y - 6, 12, 12));
            }
        }
    }

    private Pen LinePen(int index) => Pen(theme.Series(index), 2, index switch
    {
        0 => null,
        1 => new DashStyle([3, 2], 0),
        2 => new DashStyle([1, 1.5], 0),
        _ => new DashStyle([4, 1.5, 1, 1.5], 0),
    });

    private static Pen Pen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness) { DashStyle = dash ?? DashStyles.Solid };
        pen.Freeze();
        return pen;
    }

    private FormattedText Text(
        string value, double size, Brush brush, double maxWidth = 400, double maxHeight = 16, Typeface? face = null) =>
        new(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? TextFace, size, brush, pixelsPerDip)
        {
            MaxTextWidth = maxWidth,
            MaxTextHeight = maxHeight,
            Trimming = TextTrimming.CharacterEllipsis,
        };

    internal static string TimeLabel(double time, string unit) =>
        unit.StartsWith('s')
            ? string.Create(CultureInfo.InvariantCulture, $"{time:0.###} s")
            : string.Create(CultureInfo.InvariantCulture, $"t={time:0}");
}
