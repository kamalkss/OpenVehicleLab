using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace OpenVehicleLab.Desktop.Controls.Instruments;

/// <summary>One signal with its value and how far that value can be trusted.</summary>
internal partial class InstrumentReadoutTile : UserControl
{
    public static readonly DependencyProperty ReadingProperty = DependencyProperty.Register(
        nameof(Reading),
        typeof(InstrumentReadingModel),
        typeof(InstrumentReadoutTile),
        new PropertyMetadata(null, static (sender, e) => ((InstrumentReadoutTile)sender).OnReadingChanged((InstrumentReadingModel?)e.OldValue)));

    /// <summary>What an unset tile shows: nothing has been observed.</summary>
    private static readonly InstrumentReadingModel Unset = new(InstrumentVisualState.Missing, "No reading");

    public InstrumentReadoutTile()
    {
        InitializeComponent();
        Render(Unset);
    }

    public InstrumentReadingModel? Reading
    {
        get => (InstrumentReadingModel?)GetValue(ReadingProperty);
        set => SetValue(ReadingProperty, value);
    }

    /// <summary>Test seam for the Windows reduced-motion setting, read at each state change.</summary>
    internal Func<bool> IsAnimationAllowed { get; set; } = static () => SystemParameters.ClientAreaAnimation;

    private void OnReadingChanged(InstrumentReadingModel? previous)
    {
        InstrumentReadingModel current = Reading ?? Unset;
        Render(current);
        if (previous is null || previous.State == current.State)
        {
            return;
        }

        // A fade marks a change of state only. Live values update without motion.
        ValueSlot.BeginAnimation(
            OpacityProperty,
            IsAnimationAllowed() ? new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(160), FillBehavior.Stop) : null);
    }

    private void Render(InstrumentReadingModel reading)
    {
        InstrumentVisualState state = reading.State;
        bool hasValue = reading.FormattedValue is not null;
        bool noObservation = state is InstrumentVisualState.Missing or InstrumentVisualState.Timeout or InstrumentVisualState.Error;
        bool unsupported = state == InstrumentVisualState.Unsupported;

        Badge.State = state;
        LabelText.Text = reading.Label;
        LabelText.SetResourceReference(TextBlock.ForegroundProperty, unsupported ? "Muted" : "Ink");

        ValueText.Text = reading.DisplayValue;
        ValueText.FontSize = state == InstrumentVisualState.Undecoded ? 18 : 30;
        ValueText.FontWeight = state == InstrumentVisualState.Valid ? FontWeights.Bold : FontWeights.Normal;
        ValueText.SetResourceReference(TextBlock.ForegroundProperty, state switch
        {
            InstrumentVisualState.Valid => "Ink",
            InstrumentVisualState.Undecoded => "StateUndecoded",
            _ => "Muted",
        });
        UnitText.Text = hasValue ? reading.Unit : string.Empty;
        UnitText.SetResourceReference(TextBlock.ForegroundProperty, "Muted");

        Hatch.Visibility = noObservation ? Visibility.Visible : Visibility.Hidden;
        Hatch.SetResourceReference(Shape.FillProperty, "StateMissingHatch");

        Frame.SetResourceReference(Shape.FillProperty, unsupported ? "SurfaceRecessed" : "Surface");
        Frame.SetResourceReference(Shape.StrokeProperty, state switch
        {
            InstrumentVisualState.Stale => "CautionLine",
            InstrumentVisualState.Unsupported => "ControlLine",
            _ => "Line",
        });
        Frame.StrokeThickness = state == InstrumentVisualState.Stale ? 2 : 1;
        Frame.StrokeDashArray = unsupported ? new DoubleCollection { 4, 3 } : null;

        // Hidden rather than Collapsed everywhere, so no state changes the layout.
        IndicatorBar.Visibility = hasValue ? Visibility.Visible : Visibility.Hidden;
        IndicatorBar.SetResourceReference(Shape.FillProperty, state == InstrumentVisualState.Stale ? "CautionLine" : "StateValid");

        AgeText.Text = reading.AgeLabel;
        AgeText.SetResourceReference(TextBlock.ForegroundProperty, "StateStale");
        AgeChip.Visibility = state == InstrumentVisualState.Stale ? Visibility.Visible : Visibility.Hidden;
        AgeChip.SetResourceReference(Border.BackgroundProperty, "StateStaleSoft");
        AgeChip.SetResourceReference(Border.BorderBrushProperty, "CautionLine");

        AutomationProperties.SetName(this, reading.AccessibleName);
    }
}
