using System.Windows;
using System.Windows.Media;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls.Charts;

namespace OpenVehicleLab.Desktop.Sensors;

/// <summary>The small graph on a card: only the shape of the values. A loss or a bad answer breaks the line, as in the large graph.</summary>
internal sealed class SensorSparkline : FrameworkElement
{
    private static readonly DependencyProperty LineProperty = DependencyProperty.Register(
        "Line", typeof(Brush), typeof(SensorSparkline), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));

    private SignalChartProjection? _graph;

    public SensorSparkline()
    {
        Height = 36;
        IsHitTestVisible = false;
        SetResourceReference(LineProperty, "Series1");
    }

    public SignalChartProjection? Graph
    {
        get => _graph;
        set
        {
            _graph = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        if (_graph is not { EmptyReason: null } graph || ActualWidth < 10)
        {
            return;
        }

        var brush = (Brush)GetValue(LineProperty);
        var pen = new Pen(brush, 1.5) { LineJoin = PenLineJoin.Round };
        double time = Math.Max(1e-9, graph.MaxTime - graph.MinTime);
        double span = Math.Max(1e-9, graph.MaxValue - graph.MinValue);
        Point At(SignalChartPoint p) => new(
            2 + ((p.TimeCoordinate - graph.MinTime) / time * (ActualWidth - 4)),
            ActualHeight - 3 - ((p.Value - graph.MinValue) / span * (ActualHeight - 6)));
        foreach (Point[] line in TelemetryChartSeries.From(graph).Polylines.Select(line => line.Select(At).ToArray()))
        {
            if (line.Length == 1)
            {
                drawingContext.DrawEllipse(brush, null, line[0], 1.5, 1.5);
                continue;
            }

            var shape = new StreamGeometry();
            using (StreamGeometryContext draw = shape.Open())
            {
                draw.BeginFigure(line[0], isFilled: false, isClosed: false);
                draw.PolyLineTo(line[1..], isStroked: true, isSmoothJoin: true);
            }

            drawingContext.DrawGeometry(null, pen, shape);
        }
    }
}
