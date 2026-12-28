using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Themes;

namespace OpenVehicleLab.Desktop.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class SessionContextStripTests
{
    private static readonly string[] IconKeys =
    [
        "IconMonitor", "IconCheckUp", "IconDiary", "IconStart", "IconVehicle", "IconFault", "IconSensors", "IconResearch", "IconCompare", "IconEvidence", "IconModules", "IconDiscovery", "IconMap", "IconWiki", "IconTrends",
        "IconPlay", "IconPause", "IconStepBack", "IconStepForward", "IconLock", "IconCheckCircle",
        "IconWarningTriangle", "IconSun", "IconMoon", "IconCpu", "IconPulse", "IconOffline",
    ];

    [SetUp]
    public void RegisterPackScheme() => _ = Application.Current;

    [TearDown]
    public void RestoreMotion() => MotionTokens.MotionOverride = null;

    [Test]
    public void EveryIconLoadsAsADistinctFrozenGeometryInsideItsViewbox()
    {
        var icons = new ResourceDictionary { Source = Pack("Themes/Icons.xaml") };

        Assert.That(icons.Keys.Cast<string>(), Is.EquivalentTo(IconKeys));
        var shapes = new List<string>();
        foreach (string key in IconKeys)
        {
            Geometry geometry = (Geometry)icons[key];
            Assert.That(geometry.IsFrozen, Is.True, key);
            Assert.That(geometry.Bounds.IsEmpty, Is.False, key);
            Assert.That(new Rect(0, 0, 24, 24).Contains(geometry.Bounds), Is.True, $"{key} {geometry.Bounds}");
            shapes.Add(geometry.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.That(shapes, Is.Unique);
    }

    [TestCase(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, "SYNTHETIC")]
    [TestCase(EvidenceOrigin.Synthetic, AcquisitionMethod.FileImport, "SYNTHETIC · FILE IMPORT")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter, "PHYSICAL")]
    [TestCase(EvidenceOrigin.Physical, AcquisitionMethod.FileImport, "PHYSICAL (AS DECLARED) · FILE IMPORT")]
    [TestCase(EvidenceOrigin.Unknown, AcquisitionMethod.FileImport, "FILE IMPORT · ORIGIN UNKNOWN")]
    [TestCase(EvidenceOrigin.Unknown, AcquisitionMethod.LiveAdapter, "ORIGIN UNKNOWN")]
    public void OriginPillNeverHidesOriginOrImport(EvidenceOrigin origin, AcquisitionMethod method, string expected)
    {
        SessionContextStrip strip = Strip();
        strip.Origin = origin;
        strip.Acquisition = method;

        Assert.That(strip.OriginText.Text, Is.EqualTo(expected));
        Assert.That(AutomationProperties.GetName(strip.OriginPill), Is.EqualTo("Evidence origin: " + expected));
    }

    [Test]
    public void SyntheticImportAndPhysicalDifferInWordsIconBorderAndColour()
    {
        (string Text, string Icon, string Border, Color Colour)[] looks =
        [
            .. new[]
            {
                (EvidenceOrigin.Synthetic, AcquisitionMethod.Generator),
                (EvidenceOrigin.Unknown, AcquisitionMethod.FileImport),
                (EvidenceOrigin.Physical, AcquisitionMethod.LiveAdapter),
                (EvidenceOrigin.Unknown, AcquisitionMethod.Generator),
            }.Select(pair =>
            {
                SessionContextStrip strip = Strip();
                strip.Origin = pair.Item1;
                strip.Acquisition = pair.Item2;
                return (
                    strip.OriginText.Text,
                    strip.OriginIcon.Data!.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    $"{strip.OriginFrame.StrokeThickness}:{strip.OriginFrame.StrokeDashArray}",
                    Colour(strip.OriginText.Foreground));
            }),
        ];

        Assert.That(looks.Select(static l => l.Text), Is.Unique);
        Assert.That(looks.Select(static l => l.Icon), Is.Unique);
        Assert.That(looks.Select(static l => l.Border), Is.Unique);
        Assert.That(looks.Take(3).Select(static l => l.Colour), Is.Unique);
    }

    [Test]
    public void CompleteAndIncompleteAreUnmistakable()
    {
        SessionContextStrip complete = Strip();
        complete.Completeness = CompletenessStatus.Complete;
        complete.CompletenessDetail = "stale detail from the previous session";
        SessionContextStrip incomplete = Strip();
        incomplete.Completeness = CompletenessStatus.Incomplete;
        incomplete.CompletenessDetail = "KnownSourceLoss (3)";

        Assert.That(complete.CompletenessText.Text, Is.EqualTo("COMPLETE"));
        Assert.That(incomplete.CompletenessText.Text, Is.EqualTo("INCOMPLETE · KnownSourceLoss (3)"));
        Assert.That(incomplete.CompletenessIcon.Data, Is.Not.SameAs(complete.CompletenessIcon.Data));
        Assert.That(AutomationProperties.GetName(incomplete.CompletenessButton), Does.Contain("INCOMPLETE").And.Contain("KnownSourceLoss"));
        Assert.That(incomplete.CompletenessButton.ToolTip, Does.Contain("KnownSourceLoss (3)"));

        incomplete.CompletenessDetail = string.Empty;
        Assert.That(incomplete.CompletenessText.Text, Is.EqualTo("INCOMPLETE · reason not recorded"));
    }

    [Test]
    public void AnUnsetStripClaimsNothing()
    {
        SessionContextStrip strip = Strip();

        Assert.That(strip.OriginText.Text, Is.EqualTo("ORIGIN UNKNOWN"));
        Assert.That(strip.CompletenessText.Text, Is.EqualTo("COMPLETENESS UNKNOWN"));
        Assert.That(strip.ModePill.Visibility, Is.EqualTo(Visibility.Collapsed));
        Assert.That(strip.WarningLine.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [TestCase("Replay", "REPLAY")]
    [TestCase("Simulator", "SIMULATOR")]
    [TestCase("RawCan", "RAW CAN")]
    [TestCase("PhysicalLocked", "PHYSICAL LOCKED (G1–G5)")]
    public void ModePillNamesTheMode(string mode, string expected)
    {
        SessionContextStrip strip = Strip();

        strip.Mode = Enum.Parse<SessionContextMode>(mode);

        Assert.That(strip.ModeText.Text, Is.EqualTo(expected));
        Assert.That(AutomationProperties.GetName(strip.ModePill), Is.EqualTo("Mode: " + expected));
    }

    [Test]
    public void WarningLineWrapsInFullAndDisappearsWhenCleared()
    {
        SessionContextStrip strip = Strip();

        strip.WarningText = "PARTIAL ANALYSIS • manual DTC overlay";
        Assert.That(strip.WarningLine.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(strip.WarningMessage.TextWrapping, Is.EqualTo(TextWrapping.Wrap));
        Assert.That(strip.WarningMessage.Text, Is.EqualTo("PARTIAL ANALYSIS • manual DTC overlay"));

        strip.WarningText = " ";
        Assert.That(strip.WarningLine.Visibility, Is.EqualTo(Visibility.Collapsed));
    }

    [Test]
    public void ClickingAnIncompletePillRaisesTheEvent()
    {
        SessionContextStrip strip = Strip();
        strip.Completeness = CompletenessStatus.Incomplete;
        int raised = 0;
        strip.CompletenessClicked += (_, _) => raised++;

        strip.CompletenessButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        Assert.That(raised, Is.EqualTo(1));
        Assert.That(strip.CompletenessButton.Focusable, Is.True);
        Layout(strip);
        Assert.That(strip.CompletenessButton.ActualHeight, Is.GreaterThanOrEqualTo(32));
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void PillAndSegmentTextStaysReadable(string theme)
    {
        SessionContextStrip strip = Strip(theme);
        strip.Mode = SessionContextMode.PhysicalLocked;
        strip.Completeness = CompletenessStatus.Incomplete;
        strip.WarningText = "partial";
        foreach (EvidenceOrigin origin in Enum.GetValues<EvidenceOrigin>())
        {
            strip.Origin = origin;
            AssertReadable(Colour(strip.OriginText.Foreground), Colour(strip.OriginFrame.Fill), $"{theme} {origin}");
        }

        AssertReadable(Colour(strip.ModeText.Foreground), Colour(strip.ModeFrame.Fill), theme + " mode");
        AssertReadable(Colour(strip.CompletenessText.Foreground), Colour(strip.CompletenessButton.Background), theme + " incomplete");
        AssertReadable(Colour(strip.WarningMessage.Foreground), Colour(strip.WarningLine.Background), theme + " warning");
        strip.Completeness = CompletenessStatus.Complete;
        AssertReadable(Colour(strip.CompletenessText.Foreground), Colour(strip.CompletenessButton.Background), theme + " complete");

        SlidingSegmentedBar bar = Bar(theme);
        bar.SelectedIndex = 0;
        Color track = Colour(bar.Track.Background);
        AssertReadable(Colour(bar.Segments[0].Foreground), Colour(bar.Indicator.Background), theme + " selected");
        AssertReadable(Colour(bar.Segments[1].Foreground), track, theme + " idle");
        AssertReadable(Colour(bar.Segments[3].Foreground), track, theme + " locked");
    }

    [Test]
    public void LockedAndDisabledSegmentsCannotBeSelected()
    {
        SlidingSegmentedBar bar = Bar();
        bar.SelectedIndex = 1;
        var raised = new List<int>();
        bar.SelectedIndexChanged += (_, _) => raised.Add(bar.SelectedIndex);

        foreach (int refused in new[] { 2, 3, 9, -5 })
        {
            bar.SelectedIndex = refused;
            Assert.That(bar.SelectedIndex, Is.EqualTo(1), $"accepted {refused}");
        }

        Assert.That(raised, Is.Empty);
        Assert.That(bar.Segments[2].IsEnabled, Is.False, "disabled");
        Assert.That(bar.Segments[3].IsEnabled, Is.False, "locked, although its item says enabled");
        Assert.That(AutomationProperties.GetName(bar.Segments[3]), Is.EqualTo("Physical, locked"));
        Assert.That(AutomationProperties.GetName(bar.Segments[2]), Is.EqualTo("Raw CAN, unavailable"));
        Assert.That(ToolTipService.GetShowOnDisabled(bar.Segments[3]), Is.True);
        Assert.That(bar.Segments[3].ToolTip, Is.EqualTo("Gates G1–G5 are unpassed"));
        Assert.That(LockIcons(bar.Segments[3]), Is.EqualTo(1));
        Assert.That(LockIcons(bar.Segments[0]), Is.Zero);
    }

    [Test]
    public void CheckingASegmentAndArrowKeysSkipWhatIsLocked()
    {
        SlidingSegmentedBar bar = Bar();
        bar.SelectedIndex = 0;

        bar.Segments[1].IsChecked = true;
        Assert.That(bar.SelectedIndex, Is.EqualTo(1));

        Assert.That(bar.Step(+1), Is.False, "only locked or disabled segments remain to the right");
        Assert.That(bar.SelectedIndex, Is.EqualTo(1));
        Assert.That(bar.Step(-1), Is.True);
        Assert.That(bar.SelectedIndex, Is.EqualTo(0));
    }

    [Test]
    public void ReducedMotionSnapsTheIndicatorImmediately()
    {
        MotionTokens.MotionOverride = false;
        SlidingSegmentedBar bar = Bar();
        bar.SelectedIndex = 0;
        Layout(bar);

        bar.SelectedIndex = 1;

        Assert.That(bar.IndicatorShift.HasAnimatedProperties, Is.False);
        Assert.That(bar.IndicatorShift.X, Is.GreaterThan(0).And.EqualTo(bar.SlotWidth).Within(0.01));
    }

    [Test]
    public void AllowedMotionAnimatesTheTransformAndNeverTheLayout()
    {
        MotionTokens.MotionOverride = true;
        SlidingSegmentedBar bar = Bar();
        bar.SelectedIndex = 0;
        Layout(bar);
        double width = bar.Indicator.Width;

        bar.SelectedIndex = 1;

        Assert.That(bar.IndicatorShift.HasAnimatedProperties, Is.True);
        Assert.That((double)bar.IndicatorShift.GetAnimationBaseValue(TranslateTransform.XProperty), Is.EqualTo(bar.SlotWidth).Within(0.01));
        Assert.That(bar.Indicator.HasAnimatedProperties, Is.False);
        Assert.That(bar.Indicator.Width, Is.EqualTo(width));

        MotionTokens.MotionOverride = false;
        bar.SelectedIndex = 0;
        Assert.That(bar.IndicatorShift.HasAnimatedProperties, Is.False, "switching motion off also stops a running slide");
        Assert.That(bar.IndicatorShift.X, Is.Zero);
    }

    [Test]
    public void NothingSelectedShowsNoIndicator()
    {
        SlidingSegmentedBar bar = Bar();

        Assert.That(bar.SelectedIndex, Is.EqualTo(-1));
        Assert.That(bar.Indicator.Visibility, Is.EqualTo(Visibility.Hidden));

        bar.SelectedIndex = 1;
        bar.Items = [new SegmentItem("Replay"), new SegmentItem("Physical", IsLocked: true)];
        Assert.That(bar.SelectedIndex, Is.EqualTo(-1), "the selection is now locked");
    }

    [Test]
    public void MotionDurationsAreFixedAndEasingNeverOvershoots()
    {
        TimeSpan[] durations = [MotionTokens.HoverIn, MotionTokens.HoverOut, MotionTokens.Press, MotionTokens.PanelOpen, MotionTokens.PanelClose, MotionTokens.SlideIndicator];
        Assert.That(durations.Select(static d => d.TotalMilliseconds), Is.EqualTo(new double[] { 150, 120, 90, 200, 120, 240 }));

        foreach (var easing in new[] { MotionTokens.EaseOut(), MotionTokens.EaseInOut() })
        {
            for (int i = 0; i <= 100; i++)
            {
                Assert.That(easing.Ease(i / 100.0), Is.InRange(0.0, 1.0));
            }
        }

        MotionTokens.MotionOverride = false;
        Assert.That(MotionTokens.IsMotionAllowed, Is.False);
        MotionTokens.MotionOverride = null;
        Assert.That(MotionTokens.IsMotionAllowed, Is.EqualTo(SystemParameters.ClientAreaAnimation));
    }

    private static Uri Pack(string path) => new("/OpenVehicleLab.Desktop;component/" + path, UriKind.Relative);

    private static ResourceDictionary Tokens(string theme) => new() { Source = Pack($"Themes/{theme}Tokens.xaml") };

    private static SessionContextStrip Strip(string theme = "Light")
    {
        var strip = new SessionContextStrip();
        strip.Resources.MergedDictionaries.Add(Tokens(theme));
        return strip;
    }

    private static SlidingSegmentedBar Bar(string theme = "Light")
    {
        var bar = new SlidingSegmentedBar();
        bar.Resources.MergedDictionaries.Add(Tokens(theme));
        bar.Items =
        [
            new SegmentItem("Replay"),
            new SegmentItem("Simulator"),
            new SegmentItem("Raw CAN", IsEnabled: false),
            new SegmentItem("Physical", ToolTip: "Gates G1–G5 are unpassed", IsLocked: true),
        ];
        return bar;
    }

    private static void Layout(FrameworkElement element)
    {
        element.Measure(new Size(900, 200));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
    }

    private static int LockIcons(DependencyObject root) =>
        LogicalTreeHelper.GetChildren(root).OfType<object>().Sum(static child =>
            (child is ChromeIcon ? 1 : 0) + (child is DependencyObject nested ? LockIcons(nested) : 0));

    private static Color Colour(Brush brush) => ((SolidColorBrush)brush).Color;

    private static void AssertReadable(Color text, Color background, string what)
    {
        static double Luminance(Color c)
        {
            static double Linear(byte channel)
            {
                double value = channel / 255.0;
                return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            }

            return (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        }

        double first = Luminance(text);
        double second = Luminance(background);
        double ratio = (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        Assert.That(ratio, Is.GreaterThanOrEqualTo(4.5), $"{what} is {ratio:F2}");
    }
}
