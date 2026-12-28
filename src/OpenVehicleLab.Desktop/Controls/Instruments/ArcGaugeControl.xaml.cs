using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>
/// A 240 degree arc gauge. The arc only shows where a value lies on a fixed display scale. Without a value it shows an
/// empty track and two dashes, never a zero.
/// </summary>
internal partial class ArcGaugeControl : UserControl
{
    public const string NoValue = "--";
    private const double Sweep = 240;
    private const double Start = 150;
    private const double Radius = 44;
    private static readonly Point Centre = new(55, 52);

    public static readonly DependencyProperty TitleProperty = Register(nameof(Title), typeof(string), string.Empty);
    public static readonly DependencyProperty ValueTextProperty = Register(nameof(ValueText), typeof(string), NoValue);
    public static readonly DependencyProperty UnitProperty = Register(nameof(Unit), typeof(string), string.Empty);
    public static readonly DependencyProperty NormalizedFillProperty = Register(nameof(NormalizedFill), typeof(double?), null);
    public static readonly DependencyProperty VisualStateProperty = Register(nameof(VisualState), typeof(GaugeVisualState), GaugeVisualState.NotRead);

    public ArcGaugeControl()
    {
        InitializeComponent();
        Track.Data = Arc(Sweep);
        Render();
    }

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string ValueText
    {
        get => (string)GetValue(ValueTextProperty);
        set => SetValue(ValueTextProperty, value);
    }

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>0 to 1 on the display scale, or null when there is no value.</summary>
    public double? NormalizedFill
    {
        get => (double?)GetValue(NormalizedFillProperty);
        set => SetValue(NormalizedFillProperty, value);
    }

    public GaugeVisualState VisualState
    {
        get => (GaugeVisualState)GetValue(VisualStateProperty);
        set => SetValue(VisualStateProperty, value);
    }

    internal string ShownText => Number.Text;

    internal bool ShowsFill => Fill.Visibility == Visibility.Visible;

    private static DependencyProperty Register(string name, Type type, object? initial) => DependencyProperty.Register(
        name, type, typeof(ArcGaugeControl), new PropertyMetadata(initial, static (sender, _) => ((ArcGaugeControl)sender).Render()));

    private static PathGeometry Arc(double degrees)
    {
        static Point At(double angle) => new(
            Centre.X + (Radius * Math.Cos(angle * Math.PI / 180)), Centre.Y + (Radius * Math.Sin(angle * Math.PI / 180)));
        var arc = new ArcSegment(At(Start + degrees), new Size(Radius, Radius), 0, degrees > 180, SweepDirection.Clockwise, true);
        return new PathGeometry([new PathFigure(At(Start), [arc], false)]);
    }

    private void Render()
    {
        bool has = VisualState is GaugeVisualState.Valid or GaugeVisualState.Caution or GaugeVisualState.Fault;
        TitleText.Text = Title;
        Number.Text = has ? ValueText : NoValue;
        Number.SetResourceReference(TextBlock.ForegroundProperty, has ? "Ink" : "Muted");
        UnitText.Text = Unit;
        double fill = has && NormalizedFill is { } share ? Math.Clamp(share, 0, 1) : 0;
        Fill.Visibility = fill > 0 ? Visibility.Visible : Visibility.Hidden;
        Fill.Data = fill > 0 ? Arc(Sweep * fill) : null;
        string tone = VisualState switch { GaugeVisualState.Caution => "Caution", GaugeVisualState.Fault => "Fault", _ => "Teal" };
        Fill.SetResourceReference(Shape.StrokeProperty, tone);
        // A word beside the colour, so the meaning never depends on colour alone.
        StateText.Text = VisualState switch
        {
            GaugeVisualState.Caution => "Caution",
            GaugeVisualState.Fault => "Fault",
            GaugeVisualState.Missing => "No value now",
            GaugeVisualState.NotRead => "Not read",
            _ => string.Empty,
        };
        StateText.SetResourceReference(TextBlock.ForegroundProperty, has ? tone : "Muted");
        AutomationProperties.SetName(this, has ? $"{Title}: {ValueText} {Unit} {StateText.Text}".TrimEnd() : $"{Title}: {StateText.Text}");
    }
}
