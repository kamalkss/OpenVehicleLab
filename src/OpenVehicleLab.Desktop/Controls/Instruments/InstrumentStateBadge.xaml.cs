using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>A state as glyph, word and tint together, so its meaning never depends on colour alone.</summary>
internal partial class InstrumentStateBadge : UserControl
{
    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State),
        typeof(InstrumentVisualState),
        typeof(InstrumentStateBadge),
        new PropertyMetadata(InstrumentVisualState.Missing, static (sender, _) => ((InstrumentStateBadge)sender).Render()),
        static value => Enum.IsDefined((InstrumentVisualState)value));

    public InstrumentStateBadge()
    {
        InitializeComponent();
        Render();
    }

    /// <summary>Defaults to Missing: an unset badge must never claim a valid reading.</summary>
    public InstrumentVisualState State
    {
        get => (InstrumentVisualState)GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    private void Render()
    {
        (string glyph, string text, string background, string border) = State switch
        {
            InstrumentVisualState.Valid => ("M1,6.5 L4.5,10 L11,2.5", "StateValid", "GoodSoft", "GoodLine"),
            InstrumentVisualState.Stale => ("M1,6 A5,5 0 1 1 11,6 A5,5 0 1 1 1,6 M6,3 L6,6 L8.5,7.5", "StateStale", "StateStaleSoft", "CautionLine"),
            InstrumentVisualState.Missing => ("M1,6 A5,5 0 1 1 11,6 A5,5 0 1 1 1,6 M3.5,6 L8.5,6", "StateMissing", "SurfaceRecessed", "ControlLine"),
            InstrumentVisualState.Timeout => ("M2.5,1 L9.5,1 L2.5,11 L9.5,11 Z", "Caution", "CautionSoft", "CautionLine"),
            InstrumentVisualState.Error => ("M6,1 L11,10.5 L1,10.5 Z M6,4.5 L6,7 M6,8.8 L6,9", "Fault", "FaultSoft", "FaultLine"),
            InstrumentVisualState.Unsupported => ("M1,6 A5,5 0 1 1 11,6 A5,5 0 1 1 1,6 M2.5,9.5 L9.5,2.5", "StateUnsupported", "SurfaceRecessed", "ControlLine"),
            InstrumentVisualState.Undecoded => ("M4,1.5 L1,6 L4,10.5 M8,1.5 L11,6 L8,10.5", "StateUndecoded", "InfoSoft", "InfoLine"),
            _ => throw new InvalidOperationException($"No badge for state {State}."),
        };

        Glyph.Data = Geometry.Parse(glyph);
        Glyph.SetResourceReference(Shape.StrokeProperty, text);
        Caption.Text = State.ToString().ToUpperInvariant();
        Caption.SetResourceReference(TextBlock.ForegroundProperty, text);
        Chip.SetResourceReference(Border.BackgroundProperty, background);
        Chip.SetResourceReference(Border.BorderBrushProperty, border);
        AutomationProperties.SetName(this, $"State: {State}");
    }
}
