using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Controls.Charts;

namespace OpenVehicleLab.Desktop.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class TelemetryChartControlTests
{
    private static readonly Size Standard = new(900, 360);
    private static readonly Size Compact = new(320, 170);
    private static readonly int[] TwoTwoOne = [2, 2, 1];
    private static readonly int[] TwoOneOne = [2, 1, 1];

    [SetUp]
    public void RegisterPackScheme() => _ = Application.Current;

    [Test]
    public void SingleSeriesRendersRunsGapsAndInvalidMarkersAtBothSizes()
    {
        foreach (Size size in new[] { Standard, Compact, new Size(40, 20) })
        {
            TelemetryChartControl chart = Chart(size);

            Assert.That(() => Show(chart, Single()), Throws.Nothing);
            Assert.That(chart.Message, Is.Null);
            Assert.That(chart.Data.Series.Single().Polylines.Select(static p => p.Length), Is.EqualTo(TwoTwoOne));
            Assert.That(chart.Data.Series.Single().Invalid, Has.Length.EqualTo(1));
        }
    }

    [Test]
    public void GapBandSpansTheRecordedSamplesAroundTheDeclaredLoss()
    {
        TelemetryChartControl chart = Chart(Standard, Single());

        TelemetryChartGap gap = chart.Data.Series.Single().Gaps.Single();

        Assert.That((gap.Time, gap.Start, gap.End), Is.EqualTo((3.0, 2.0, 4.0)));
    }

    [Test]
    public void ARunThatStraddlesAMarkerIsStillBroken()
    {
        SignalChartProjection careless = Projection("rpm", [[Point(1, 800), Point(2, 900), Point(4, 950), Point(6, 990)]], [Invalid(5)], [3.0]);

        TelemetryChartControl chart = Chart(Standard, careless);

        Assert.That(chart.Data.Series.Single().Polylines.Select(static p => p.Length), Is.EqualTo(TwoOneOne));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ComparisonRendersWithSharedAndIndependentAxes(bool shared)
    {
        TelemetryChartControl chart = Chart(Standard);
        chart.DualProjection = Dual(shared);
        Layout(chart);

        Assert.That(chart.Message, Is.Null);
        Assert.That(chart.Data.Series, Has.Length.EqualTo(2));
        (double MinValue, double MaxValue) a = (chart.Data.Series[0].MinValue, chart.Data.Series[0].MaxValue);
        (double MinValue, double MaxValue) b = (chart.Data.Series[1].MinValue, chart.Data.Series[1].MaxValue);
        Assert.That(a == b, Is.EqualTo(shared));
        // Series differ by line style as well as colour.
        Pen[] linePens = Pens(chart.StaticDrawing).Where(static p => p.Thickness == 2).ToArray();
        Assert.That(linePens.Any(static p => p.DashStyle.Dashes.Count == 0), Is.True, "Series A solid");
        Assert.That(linePens.Any(static p => p.DashStyle.Dashes.Count > 0), Is.True, "Series B dashed");
    }

    [Test]
    public void HoveringInsideAGapSnapsToARecordedSampleAndSaysSo()
    {
        SignalChartProjection projection = Single();
        TelemetryChartControl chart = Chart(Standard, projection);
        SignalChartPoint[] recorded = projection.SegmentRuns.SelectMany(static r => r.Points).Concat(projection.InvalidMarkers).ToArray();

        foreach (double time in new[] { 2.1, 2.9, 3.0, 3.1, 3.9 })
        {
            chart.InspectAt(new Point(chart.Plot.MapX(time), chart.Plot.Area.Top + 5));

            Assert.That(recorded.Any(p => ReferenceEquals(p, chart.Inspected!.Point)), Is.True);
            // Exactly at the midpoint both neighbours are equally near; the earlier one wins.
            Assert.That(chart.Inspected!.Point.TimeCoordinate, Is.EqualTo(time <= 3.0 ? 2.0 : 4.0));
            Assert.That(chart.ReadoutText, Does.Contain("loss gap"));
        }

        chart.InspectAt(new Point(chart.Plot.MapX(1.0), chart.Plot.Area.Bottom - 2));
        Assert.That(chart.ReadoutText, Does.Not.Contain("loss gap"));
    }

    [Test]
    public void AnInvalidSampleNeverShowsItsPlaceholderZero()
    {
        TelemetryChartControl chart = Chart(Standard, Single());
        TelemetryChartSample? raised = null;
        chart.InspectedPointChanged += (_, e) => raised = e.Sample;

        chart.InspectAt(new Point(chart.Plot.MapX(5.0), chart.Plot.Area.Bottom - 8));

        Assert.That(raised, Is.SameAs(chart.Inspected));
        Assert.That(raised!.IsValid, Is.False);
        Assert.That(raised.Value, Is.Null);
        Assert.That(chart.ReadoutText, Does.Contain("INVALID/MISSING"));
    }

    [Test]
    public void ArrowKeysStepEveryRecordedSampleInTimeOrderAndEscapeClears()
    {
        TelemetryChartControl chart = Chart(Standard, Single());
        var seen = new List<double>();

        for (int i = 0; i < 8; i++)
        {
            Assert.That(chart.HandleKey(Key.Right), Is.True);
            seen.Add(chart.Inspected!.Point.TimeCoordinate);
        }

        Assert.That(seen, Is.EqualTo(new double[] { 1, 2, 4, 4.5, 5, 6, 6, 6 }), "stops at the last sample");
        chart.HandleKey(Key.Left);
        Assert.That(chart.Inspected!.Point.TimeCoordinate, Is.EqualTo(5));
        Assert.That(AutomationProperties.GetName(chart), Does.Contain("5 s"));
        Assert.That(chart.HandleKey(Key.Escape), Is.True);
        Assert.That(chart.Inspected, Is.Null);
        Assert.That(chart.ReadoutText, Is.Null);
        Assert.That(chart.HandleKey(Key.Left), Is.True);
        Assert.That(chart.Inspected!.Point.TimeCoordinate, Is.EqualTo(6), "Left from nothing starts at the end");
        Assert.That(chart.HandleKey(Key.A), Is.False);
    }

    [Test]
    public void RealKeyEventsReachTheChart()
    {
        TelemetryChartControl chart = Chart(Standard, Single());
        using var source = new HwndSource(new HwndSourceParameters("chart-test") { WindowStyle = 0 });
        var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Right) { RoutedEvent = Keyboard.KeyDownEvent };

        chart.RaiseEvent(args);

        Assert.That(chart.Focusable, Is.True);
        Assert.That(args.Handled, Is.True);
        Assert.That(chart.Inspected, Is.Not.Null);
    }

    [Test]
    public void ReadoutStaysInsideThePlotAtEveryEdge()
    {
        foreach (Size size in new[] { Standard, Compact })
        {
            TelemetryChartControl chart = Chart(size, Single());
            for (int i = 0; i < 6; i++)
            {
                chart.HandleKey(Key.Right);
                Rect card = chart.ReadoutBounds!.Value;

                Assert.That(chart.Plot.Area.Contains(card), Is.True, $"{size} sample {i}: {card} in {chart.Plot.Area}");
            }
        }
    }

    [Test]
    public void CrosshairAndPlayheadNeverRedrawTheSeries()
    {
        TelemetryChartControl chart = Chart(Standard, Single());
        int drawn = chart.StaticRenderCount;

        chart.HandleKey(Key.Right);
        chart.InspectAt(new Point(chart.Plot.MapX(6), chart.Plot.Area.Top + 2));
        chart.PlayheadTimeCoordinate = 4.5;
        Layout(chart);
        chart.PlayheadTimeCoordinate = null;
        Layout(chart);

        Assert.That(chart.StaticRenderCount, Is.EqualTo(drawn));
    }

    [TestCase(4.5, true)]
    [TestCase(99.0, false)]
    [TestCase(double.NaN, false)]
    [TestCase(null, false)]
    public void PlayheadIsDrawnOnlyInsideTheTimeRange(double? time, bool drawn)
    {
        TelemetryChartControl chart = Chart(Standard, Single());

        chart.PlayheadTimeCoordinate = time;

        Assert.That(Pens(chart.OverlayDrawing).Any(), Is.EqualTo(drawn));
    }

    [Test]
    public void EmptyAndUnavailableReasonsReplaceEveryEarlierVisual()
    {
        const string Empty = "Only 1 valid timestamped sample exists; never extrapolated.";
        const string Unavailable = "Observations do not share a common ClockSegment.";
        TelemetryChartControl chart = Chart(Standard, Single());
        chart.HandleKey(Key.Right);

        Show(chart, Single() with { EmptyReason = Empty });

        Assert.That(chart.Message, Is.EqualTo(Empty));
        Assert.That(chart.Inspected, Is.Null);
        Assert.That(chart.Data.Series, Is.Empty);
        Assert.That(Pens(chart.StaticDrawing), Is.Empty);
        Assert.That(chart.HandleKey(Key.Right), Is.False);
        Assert.That(AutomationProperties.GetName(chart), Does.Contain(Empty));

        chart.DualProjection = Dual(shared: false) with { UnavailableReason = Unavailable };
        Layout(chart);

        Assert.That(chart.Message, Is.EqualTo(Unavailable), "a comparison takes precedence");
        Assert.That(Pens(chart.StaticDrawing), Is.Empty);
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void EverythingDrawnIsFrozenAndUsesTheThemeTokens(string theme)
    {
        TelemetryChartControl chart = Chart(Standard, theme: theme);
        chart.DualProjection = Dual(shared: false);
        Layout(chart);
        chart.HandleKey(Key.Right);
        chart.PlayheadTimeCoordinate = 2;

        foreach (Drawing drawing in new[] { chart.StaticDrawing, chart.OverlayDrawing }.SelectMany(Flatten))
        {
            if (drawing is GeometryDrawing shape)
            {
                Assert.That(shape.Brush?.IsFrozen ?? true, Is.True);
                Assert.That(shape.Pen?.IsFrozen ?? true, Is.True);
                Assert.That(shape.Geometry is not StreamGeometry || shape.Geometry.IsFrozen, Is.True);
            }
        }

        Color series = ((SolidColorBrush)Tokens(theme)["Series1"]).Color;
        Assert.That(Pens(chart.StaticDrawing).Any(p => p.Brush is SolidColorBrush b && b.Color == series), Is.True);
    }

    [Test]
    public void SwitchingThemeRedrawsInTheNewColours()
    {
        TelemetryChartControl chart = Chart(Standard, Single());

        chart.Resources.MergedDictionaries[0] = Tokens("Dark");
        Layout(chart);

        Color series = ((SolidColorBrush)Tokens("Dark")["Series1"]).Color;
        Assert.That(Pens(chart.StaticDrawing).Any(p => p.Brush is SolidColorBrush b && b.Color == series), Is.True);
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void FourTracesAreDrawnInTheirOwnColoursAtBothSizes(string theme)
    {
        foreach (Size size in new[] { Standard, Compact })
        {
            TelemetryChartControl chart = Chart(size, theme: theme);
            chart.MultiProjection = Four();
            Layout(chart);

            Assert.That(chart.Message, Is.Null);
            Assert.That(chart.Data.Series.Select(static s => s.Unit), Is.EqualTo(FourUnits).AsCollection);
            foreach (string token in new[] { "Series1", "Series2", "Series3", "Series4" })
            {
                Color colour = ((SolidColorBrush)Tokens(theme)[token]).Color;
                Assert.That(Pens(chart.StaticDrawing).Any(p => p.Brush is SolidColorBrush b && b.Color == colour), Is.True, token);
            }
        }
    }

    [Test]
    public void TheReadoutShowsEveryTraceAtTheInspectedTimeAndNeverInterpolates()
    {
        TelemetryChartControl chart = Chart(Standard);
        chart.MultiProjection = Four();
        Layout(chart);

        // Sample order: A at 1 s, D invalid at 1 s, B at 1.5 s.
        chart.HandleKey(Key.Right);
        chart.HandleKey(Key.Right);
        chart.HandleKey(Key.Right);

        Assert.That(chart.ReadoutText, Is.EqualTo(
            "At 1.5 s\n"
            + "A: Signal rpm: 800 rpm (recorded at 1 s)\n"
            + "B: Signal degC: 40 rpm\n"
            + "C: Signal V: no data here\n"
            + "D: Signal kPa: invalid or missing (recorded at 1 s)"));
    }

    [Test]
    public void MarkersAndPrecedenceFollowTheMultiProjection()
    {
        TelemetryChartControl chart = Chart(Standard, Single());
        chart.DualProjection = Dual(shared: false);
        chart.MultiProjection = Four();
        Layout(chart);
        Assert.That(chart.Data.Series, Has.Length.EqualTo(4));

        chart.MultiProjection = null;
        Assert.That(chart.Data.Series, Has.Length.EqualTo(2), "the comparison is still there");
        chart.DualProjection = null;
        Assert.That(chart.Data.Series, Has.Length.EqualTo(1));

        chart.MultiProjection = Four() with { UnavailableReason = "No shared clock." };
        Assert.That(chart.Message, Is.EqualTo("No shared clock."));
    }

    private static readonly string[] FourUnits = ["rpm", "degC", "V", "kPa"];

    private static MultiSignalChartProjection Four() => new(
        [
            Projection("rpm", [[Point(1, 800), Point(2, 1200)]], [], []),
            Projection("degC", [[Point(1.5, 40), Point(2.5, 60)]], [], []),
            Projection("V", [[Point(2, 12), Point(3, 14)]], [], []),
            Projection("kPa", [[Point(2, 30), Point(3, 35)]], [Invalid(1)], []),
        ],
        1, [1], 1, 3, null, []);

    private static SignalChartPoint Point(double time, double value) =>
        new(time, value, (long)(time * 10), (long)(time * 1000), $"Seg #1 | {time} s | {value} rpm (append={time * 10})");

    private static SignalChartPoint Invalid(double time) =>
        new(time, 0.0, (long)(time * 10), (long)(time * 1000), $"INVALID/MISSING at Seg #1 | {time} s: Timeout");

    private static SignalChartProjection Projection(
        string unit,
        SignalChartPoint[][] runs,
        SignalChartPoint[] invalid,
        double[] gaps)
    {
        SignalChartPoint[] all = runs.SelectMany(static r => r).ToArray();
        return new SignalChartProjection(
            "obd." + unit, "Signal " + unit, "7E8", 0x01, 1, [1], "s (relative in segment)", unit,
            [.. runs.Select(static r => new SignalChartSegmentRun([.. r]))],
            [.. invalid],
            [.. gaps],
            all.Concat(invalid).Min(static p => p.TimeCoordinate),
            all.Concat(invalid).Max(static p => p.TimeCoordinate),
            all.Min(static p => p.Value),
            all.Max(static p => p.Value),
            all.Length,
            false,
            null);
    }

    /// <summary>Samples at 1 and 2, a declared loss, samples at 4 and 4.5, an invalid one at 5, then one at 6.</summary>
    private static SignalChartProjection Single() => Projection(
        "rpm",
        [[Point(1, 800), Point(2, 1200)], [Point(4, 1400), Point(4.5, 1450)], [Point(6, 1000)]],
        [Invalid(5)],
        [3.0]);

    private static DualSignalChartProjection Dual(bool shared) => new(
        Projection("rpm", [[Point(1, 800), Point(2, 1200)]], [Invalid(3)], []),
        Projection("degC", [[Point(1.5, 40), Point(2.5, 60)]], [], []),
        1, [1], 1, 3, null, shared);

    private static ResourceDictionary Tokens(string theme) =>
        new() { Source = new Uri($"/OpenVehicleLab.Desktop;component/Themes/{theme}Tokens.xaml", UriKind.Relative) };

    private static TelemetryChartControl Chart(Size size, SignalChartProjection? projection = null, string theme = "Light")
    {
        var chart = new TelemetryChartControl { Width = size.Width, Height = size.Height };
        chart.Resources.MergedDictionaries.Add(Tokens(theme));
        if (projection is not null)
        {
            chart.SingleProjection = projection;
        }

        Layout(chart);
        return chart;
    }

    private static void Show(TelemetryChartControl chart, SignalChartProjection projection)
    {
        chart.SingleProjection = projection;
        Layout(chart);
    }

    private static void Layout(TelemetryChartControl chart)
    {
        var size = new Size(chart.Width, chart.Height);
        chart.Measure(size);
        chart.Arrange(new Rect(size));
        chart.UpdateLayout();
    }

    private static IEnumerable<Drawing> Flatten(Drawing? drawing) => drawing switch
    {
        null => [],
        DrawingGroup group => group.Children.SelectMany(Flatten),
        _ => [drawing],
    };

    private static IEnumerable<Pen> Pens(Drawing? drawing) =>
        Flatten(drawing).OfType<GeometryDrawing>().Select(static d => d.Pen).OfType<Pen>();
}
