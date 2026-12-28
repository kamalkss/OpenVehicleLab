using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Controls.Chrome;

/// <summary>
/// Where the evidence came from, what the window is doing with it, and whether it is whole. Origin and acquisition
/// stay separate facts (docs/contracts/EVIDENCE.md, section 1), and nothing unset reads as physical or complete.
/// </summary>
internal partial class SessionContextStrip : UserControl
{
    public static readonly DependencyProperty OriginProperty = Register(nameof(Origin), typeof(EvidenceOrigin), EvidenceOrigin.Unknown);
    public static readonly DependencyProperty AcquisitionProperty = Register(nameof(Acquisition), typeof(AcquisitionMethod?), null);
    public static readonly DependencyProperty ModeProperty = Register(nameof(Mode), typeof(SessionContextMode?), null);
    public static readonly DependencyProperty CompletenessProperty = Register(nameof(Completeness), typeof(CompletenessStatus?), null);
    public static readonly DependencyProperty CompletenessDetailProperty = Register(nameof(CompletenessDetail), typeof(string), string.Empty);
    public static readonly DependencyProperty WarningTextProperty = Register(nameof(WarningText), typeof(string), string.Empty);

    public static readonly DependencyProperty UsesPlainWordsProperty = Register(nameof(UsesPlainWords), typeof(bool), false);

    public SessionContextStrip()
    {
        InitializeComponent();
        WarningIcon.Data = Icon("IconWarningTriangle");
        Render();
    }

    /// <summary>The completeness pill was activated; the host opens Evidence &amp; quality.</summary>
    public event EventHandler? CompletenessClicked;

    public EvidenceOrigin Origin
    {
        get => (EvidenceOrigin)GetValue(OriginProperty);
        set => SetValue(OriginProperty, value);
    }

    public AcquisitionMethod? Acquisition
    {
        get => (AcquisitionMethod?)GetValue(AcquisitionProperty);
        set => SetValue(AcquisitionProperty, value);
    }

    /// <summary>Null hides the mode pill.</summary>
    public SessionContextMode? Mode
    {
        get => (SessionContextMode?)GetValue(ModeProperty);
        set => SetValue(ModeProperty, value);
    }

    public CompletenessStatus? Completeness
    {
        get => (CompletenessStatus?)GetValue(CompletenessProperty);
        set => SetValue(CompletenessProperty, value);
    }

    /// <summary>Why the capture is incomplete, such as the reasons and loss counts. Ignored unless incomplete.</summary>
    public string CompletenessDetail
    {
        get => (string)GetValue(CompletenessDetailProperty);
        set => SetValue(CompletenessDetailProperty, value);
    }

    /// <summary>Partial analysis or manual overlay wording. Blank hides the line.</summary>
    public string WarningText
    {
        get => (string)GetValue(WarningTextProperty);
        set => SetValue(WarningTextProperty, value);
    }

    /// <summary>Says the same things in words for a car owner. It never leaves one out.</summary>
    public bool UsesPlainWords
    {
        get => (bool)GetValue(UsesPlainWordsProperty);
        set => SetValue(UsesPlainWordsProperty, value);
    }

    private static DependencyProperty Register(string name, Type type, object? defaultValue) => DependencyProperty.Register(
        name, type, typeof(SessionContextStrip),
        new PropertyMetadata(defaultValue, static (sender, _) => ((SessionContextStrip)sender).Render()));

    private void Render()
    {
        RenderOrigin();
        RenderMode();
        RenderCompleteness();

        bool warned = !string.IsNullOrWhiteSpace(WarningText);
        WarningLine.Visibility = warned ? Visibility.Visible : Visibility.Collapsed;
        WarningMessage.Text = warned ? WarningText : string.Empty;
        WarningMessage.SetResourceReference(TextBlock.ForegroundProperty, "Caution");
        WarningIcon.SetResourceReference(ChromeIcon.StrokeProperty, "Caution");
        WarningLine.SetResourceReference(Border.BackgroundProperty, "CautionSoft");
    }

    private void RenderOrigin()
    {
        bool imported = Acquisition == AcquisitionMethod.FileImport;
        string suffix = imported ? " · FILE IMPORT" : string.Empty;

        // Each look differs in icon and border pattern as well as colour. A file's claim of physical origin is only a claim.
        (string text, string icon, string colour, string fill, double width, double[] dashes) = Origin switch
        {
            EvidenceOrigin.Synthetic => ("SYNTHETIC" + suffix, "IconCpu", "OriginSynthetic", "OriginSyntheticSoft", 1.0, new double[] { 4, 2 }),
            EvidenceOrigin.Physical => ((imported ? "PHYSICAL (AS DECLARED)" : "PHYSICAL") + suffix, "IconVehicle", "OriginPhysical", "OriginPhysicalSoft", 2.0, []),
            _ when imported => ("FILE IMPORT · ORIGIN UNKNOWN", "IconEvidence", "OriginImport", "OriginImportSoft", 1.0, [1, 2]),
            _ => ("ORIGIN UNKNOWN", "IconWarningTriangle", "StateMissing", "SurfaceRecessed", 1.0, [4, 2, 1, 2]),
        };

        if (UsesPlainWords)
        {
            // A desk test is also "physical": only the line below can say whether it was a car.
            text = Origin switch
            {
                EvidenceOrigin.Synthetic => "INVENTED VALUES, NOT A CAR",
                _ when imported => "FROM A FILE, NOT CHECKED",
                EvidenceOrigin.Physical => "MEASURED BY HARDWARE",
                _ => "SOURCE NOT KNOWN",
            };
        }

        Paint(OriginText, OriginIcon, OriginFrame, colour, fill);
        OriginText.Text = text;
        OriginIcon.Data = Icon(icon);
        OriginFrame.StrokeThickness = width;
        OriginFrame.StrokeDashArray = [.. dashes];
        AutomationProperties.SetName(OriginPill, "Evidence origin: " + text);
    }

    private void RenderMode()
    {
        ModePill.Visibility = Mode is null ? Visibility.Collapsed : Visibility.Visible;
        if (Mode is not SessionContextMode mode)
        {
            return;
        }

        (string text, string icon, string colour, string fill) = mode switch
        {
            SessionContextMode.Replay => ("REPLAY", "IconPlay", "Info", "InfoSoft"),
            SessionContextMode.Simulator => ("SIMULATOR", "IconMonitor", "Info", "InfoSoft"),
            SessionContextMode.RawCan => ("RAW CAN", "IconPulse", "Info", "InfoSoft"),
            SessionContextMode.PhysicalLocked => ("PHYSICAL LOCKED (G1–G5)", "IconLock", "Muted", "SurfaceRecessed"),
            SessionContextMode.DeskBench => ("LIVE DESK BENCH", "IconPulse", "Caution", "CautionSoft"),
            SessionContextMode.LiveCar => ("LIVE CAR", "IconVehicle", "Caution", "CautionSoft"),
            _ => throw new InvalidOperationException($"No pill for mode {mode}."),
        };

        if (UsesPlainWords && mode == SessionContextMode.Replay)
        {
            text = "SAVED RECORDING";
        }

        Paint(ModeText, ModeIcon, ModeFrame, colour, fill);
        ModeText.Text = text;
        ModeIcon.Data = Icon(icon);
        AutomationProperties.SetName(ModePill, "Mode: " + text);
    }

    private void RenderCompleteness()
    {
        string reason = string.IsNullOrWhiteSpace(CompletenessDetail) ? "reason not recorded" : CompletenessDetail;
        (string text, string icon, string colour, string fill, string border) = Completeness switch
        {
            CompletenessStatus.Complete => ("COMPLETE", "IconCheckCircle", "Good", "GoodSoft", "GoodLine"),
            CompletenessStatus.Incomplete => ($"INCOMPLETE · {reason}", "IconWarningTriangle", "Caution", "CautionSoft", "CautionLine"),
            _ => ("COMPLETENESS UNKNOWN", "IconOffline", "StateMissing", "SurfaceRecessed", "ControlLine"),
        };

        if (UsesPlainWords)
        {
            text = Completeness switch
            {
                CompletenessStatus.Complete => "RECORDING COMPLETE",
                CompletenessStatus.Incomplete => "RECORDING NOT COMPLETE · some readings may be missing",
                _ => "NOT KNOWN IF COMPLETE",
            };
        }

        CompletenessText.Text = text;
        CompletenessText.SetResourceReference(TextBlock.ForegroundProperty, colour);
        CompletenessIcon.Data = Icon(icon);
        CompletenessIcon.SetResourceReference(ChromeIcon.StrokeProperty, colour);
        CompletenessButton.SetResourceReference(BackgroundProperty, fill);
        CompletenessButton.SetResourceReference(BorderBrushProperty, border);
        CompletenessButton.ToolTip = text + ". Open Evidence & quality.";
        AutomationProperties.SetName(CompletenessButton, $"Completeness: {text}. Open Evidence and quality.");
    }

    private static void Paint(TextBlock text, ChromeIcon icon, Shape frame, string colour, string fill)
    {
        text.SetResourceReference(TextBlock.ForegroundProperty, colour);
        icon.SetResourceReference(ChromeIcon.StrokeProperty, colour);
        frame.SetResourceReference(Shape.StrokeProperty, colour);
        frame.SetResourceReference(Shape.FillProperty, fill);
    }

    private Geometry Icon(string key) => (Geometry)FindResource(key);

    private void CompletenessButton_Click(object sender, RoutedEventArgs e) => CompletenessClicked?.Invoke(this, EventArgs.Empty);
}
