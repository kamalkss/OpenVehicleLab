using System.Windows;
using System.Windows.Media;

namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>Draws a 24x24 icon geometry at this element's size, keeping the line 1.5px wide at any size.</summary>
internal sealed class ChromeIcon : FrameworkElement
{
    private const double ViewBox = 24;
    private const double LineWidth = 1.5;

    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(
        nameof(Data), typeof(Geometry), typeof(ChromeIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(
        nameof(Stroke), typeof(Brush), typeof(ChromeIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public ChromeIcon()
    {
        Width = 14;
        Height = 14;
        VerticalAlignment = VerticalAlignment.Center;
    }

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public Brush? Stroke
    {
        get => (Brush?)GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        ArgumentNullException.ThrowIfNull(drawingContext);
        double scale = Math.Min(RenderSize.Width, RenderSize.Height) / ViewBox;
        if (Data is null || Stroke is null || scale <= 0)
        {
            return;
        }

        var pen = new Pen(Stroke, LineWidth / scale)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
        };
        pen.Freeze();
        drawingContext.PushTransform(new ScaleTransform(scale, scale));
        drawingContext.DrawGeometry(null, pen, Data);
        drawingContext.Pop();
    }
}
