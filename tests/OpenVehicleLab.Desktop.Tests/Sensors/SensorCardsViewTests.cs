using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Desktop.Controls.Charts;
using OpenVehicleLab.Desktop.Sensors;
using OpenVehicleLab.Desktop.Tests.Workbench;

namespace OpenVehicleLab.Desktop.Tests.Sensors;

/// <summary>The sensor page of the Simple view: find a sensor, look closer, compare, and never a judgement.</summary>
[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class SensorCardsViewTests
{
    private const string Lexus = "lexus-is250-2011";
    private static readonly string[] TwoGroups = ["Engine", "Temperature"];
    private static readonly string[] FavouritesFirst = ["Favourites", "Engine"];
    private static readonly string[] Judging = ["Good", "GoodSoft", "GoodLine", "Fault", "FaultSoft", "FaultLine", "Caution", "CautionSoft", "CautionLine", "InvalidMarker"];
    private readonly SensorFavourites _favourites = new(null);
    private Window _window = null!;
    private SensorCardsView _view = null!;

    [OneTimeSetUp]
    public void EnsureApplication() => WorkbenchIntegrationTests.EnsureApplication();

    [SetUp]
    public void ShowView()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        _view = new SensorCardsView { Favourites = _favourites, Meaning = static signal => $"Meaning of {signal}" };
        _window = new Window { Content = _view, Width = 900, Height = 600, Left = -10000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        foreach (string file in new[] { "Workbench.xaml", "Themes/LightTokens.xaml" })
        {
            _window.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/OpenVehicleLab.Desktop;component/{file}", UriKind.Relative) });
        }

        _window.Show();
    }

    [TearDown]
    public void CloseWindow()
    {
        _window.Close();
        foreach (string signal in new[] { "speed", "coolant", "oil" })
        {
            _favourites.TrySet(Lexus, signal, false);
        }
    }

    [Test]
    public void CardsAreInGroupsAndSensorsWithoutAValueSayWhy()
    {
        _view.Show(Cards(), "one", Lexus);

        Assert.Multiple(() =>
        {
            Assert.That(Groups(), Is.EqualTo(TwoGroups));
            Assert.That(Card("speed").Text, Does.Contain("Engine speed").And.Contain("900").And.Contain("rpm").And.Contain("Lowest 800").And.Contain("Highest 900"));
            Assert.That(_view.Cards.Any(static c => c.Card.SignalId == "oil"), Is.False);
            Assert.That(_view.WithoutValue.Header, Is.EqualTo("Without a value (1)"));
            Assert.That(Words(_view.WithoutValue), Has.Some.EqualTo("Asked, but no answer.").And.Some.Contains("Engine oil temperature"));
        });
    }

    [Test]
    public void FavouritesComeFirstAndStayWithTheCar()
    {
        _view.Show(Cards(), "one", Lexus);
        Click(Card("coolant").FavouriteButton);
        Assert.That(Groups(), Is.EqualTo(FavouritesFirst));
        Assert.That(Card("coolant").FavouriteButton.IsChecked, Is.True);

        _view.Show(Cards(), "two", "honda-crv-2015");
        Assert.That(Groups(), Is.EqualTo(TwoGroups));
        _favourites.TrySet(Lexus, "oil", true);
        _view.Show(Cards(), "three", Lexus);
        Assert.That(Card("oil").Text, Does.Contain("Asked, but no answer."), "a favourite without a value stays in view and says why");
        Assert.That(Card("oil").Text, Does.Not.Contain("0"));
        Assert.That(Card("oil").CompareBox.Visibility, Is.EqualTo(Visibility.Collapsed), "nothing to compare");
    }

    [TestCase("COOL", "coolant")]
    [TestCase("engine speed", "speed")]
    [TestCase("meaning coolant", "coolant")]
    public void SearchFindsNamesAndMeaning(string words, string signal)
    {
        _view.Show(Cards(), "one", Lexus);
        _view.SearchBox.Text = words;

        Assert.That(Visible(), Is.EqualTo(new[] { signal }));
    }

    [Test]
    public void SearchAlsoFindsSensorsWithoutAValueAndSaysWhenNothingFits()
    {
        _view.Show(Cards(), "one", Lexus);
        _view.SearchBox.Text = "oil";
        Assert.That(_view.WithoutValue.IsExpanded, Is.True);
        Assert.That(_view.WithoutValue.IsVisible, Is.True);

        _view.SearchBox.Text = "windscreen";
        Assert.That(_view.StatusText, Is.EqualTo("No sensor fits 'windscreen'."));
        Assert.That(_view.WithoutValue.IsVisible, Is.False);
    }

    [Test]
    public void ACardOpensALargeGraphWithItsMeaningAndAWayBack()
    {
        SensorCard? details = null;
        _view.DetailsWanted = card => details = card;
        _view.Show(Cards(), "one", Lexus);
        Click(Card("speed").OpenButton);
        _window.UpdateLayout();

        TelemetryChartControl chart = Charts().Single();
        Assert.Multiple(() =>
        {
            Assert.That(chart.ActualHeight, Is.GreaterThan(150));
            Assert.That(chart.Data.Message, Is.Null);
            Assert.That(Words(_view), Has.Some.EqualTo("Meaning of speed"));
            Assert.That(_view.SearchBox.IsVisible, Is.False);
        });
        Click(All<Button>(_view).Single(static b => AutomationProperties.GetName(b) == "Show details: Engine speed"));
        Assert.That(details!.SignalId, Is.EqualTo("speed"));

        Click(_view.BackButton);
        Assert.That(_view.SearchBox.IsVisible, Is.True);
        Assert.That(Card("speed").OpenButton.IsKeyboardFocused || !_window.IsActive, Is.True, "back where the person was");
    }

    [Test]
    public void UpToFourSensorsAreComparedEachOnItsOwnScale()
    {
        SensorCard[] five = [.. Enumerable.Range(1, 5).Select(static i => New($"s{i}", $"Sensor {i}", SensorGroup.Other, (0, i), (1, i * 10)))];
        _view.Show(five, "one", Lexus);
        Assert.That(_view.CompareButton.IsEnabled, Is.False);
        foreach (string signal in new[] { "s1", "s2", "s3", "s4" })
        {
            Card(signal).CompareBox.IsChecked = true;
        }

        Assert.That(Card("s5").CompareBox.IsEnabled, Is.False);
        Assert.That(Card("s4").CompareBox.IsEnabled, Is.True);
        Click(_view.CompareButton);
        _window.UpdateLayout();
        Assert.That(Charts().Select(static c => c.Data.Series.Single().MaxValue), Is.EqualTo(new[] { 10.0, 20, 30, 40 }));
        TelemetryChartControl second = Charts()[1];
        Assert.That(second.TransformToAncestor(_view).Transform(new Point(0, second.ActualHeight)).Y, Is.LessThanOrEqualTo(_view.ActualHeight), "two graphs are in view together");

        Click(_view.BackButton);
        Click(_view.ClearButton);
        Assert.That(Card("s1").CompareBox.IsChecked, Is.False);
        Assert.That(Card("s5").CompareBox.IsEnabled, Is.True);
    }

    [Test]
    public void AnotherRecordingStartsAtTheListAndTheSameOneKeepsYourPlace()
    {
        _view.Show(Cards(), "one", Lexus);
        Card("speed").CompareBox.IsChecked = true;
        Click(Card("speed").OpenButton);
        _view.Show(Cards(), "one", Lexus);
        Assert.That(Charts(), Has.Length.EqualTo(1), "the same recording was only analysed again");

        _view.Show(Cards(), "two", Lexus);
        Assert.That(Charts(), Is.Empty);
        Assert.That(Card("speed").CompareBox.IsChecked, Is.False);
        _view.ShowNothing();
        Assert.That(_view.StatusText, Does.StartWith("No recording is open."));
        Assert.That(_view.Cards, Is.Empty);
    }

    [Test]
    public void LiveCardsChangeInPlaceAndShowTheirAge()
    {
        SensorCard speed = Cards()[0] with { Age = "1 s ago", GraphOfPart = null };
        SensorCard waiting = Cards()[1] with { Value = null, Lowest = null, Highest = null, WhyNoValue = "Waiting for the first answer." };
        SensorCard[] now = [speed, waiting];
        _view.Follow(() => now, Lexus);
        SensorCardView shown = Card("speed");
        Assert.That(shown.Text, Does.Contain("1 s ago"));

        now = [speed with { Value = "950", Age = "0 s ago" }, Cards()[1] with { Age = "0 s ago" }];
        _view.Refresh();
        Assert.That(Card("speed"), Is.SameAs(shown), "a person may be using this card");
        Assert.That(shown.Text, Does.Contain("950").And.Contain("0 s ago"));
        Assert.That(Card("coolant").Text, Does.Contain("85"));

        now = [speed with { Value = null, WhyNoValue = "Asked, but no answer." }, now[1]];
        _view.Refresh();
        Assert.That(shown.Text, Does.Contain("Asked, but no answer.").And.Not.Contain("950"));
        Assert.That(Card("speed"), Is.SameAs(shown), "the card does not jump away");
    }

    [Test]
    public void ALiveGraphKeepsGrowingWhileItIsOpen()
    {
        SensorCard card = New("speed", "Engine speed", SensorGroup.Engine, (0, 800), (1, 900)) with { GraphOfPart = null };
        _view.Follow(() => [card], Lexus);
        Click(Card("speed").OpenButton);
        TelemetryChartControl chart = Charts().Single();

        card = New("speed", "Engine speed", SensorGroup.Engine, (0, 800), (1, 900), (2, 1000)) with { GraphOfPart = null, Value = "1000" };
        _view.Refresh();
        Assert.That(Charts().Single(), Is.SameAs(chart));
        Assert.That(chart.Data.Samples, Has.Length.EqualTo(3));
        Assert.That(Words(_view), Has.Some.Contains("1000"));
    }

    /// <summary>No limit is known for any sensor here, so no colour may say good, bad or careful.</summary>
    [Test]
    public void CardsHaveNoColourForGoodOrBad()
    {
        _favourites.TrySet(Lexus, "speed", true);
        _view.Show(Cards(), "one", Lexus);
        _window.UpdateLayout();
        System.Windows.Media.Color[] judging = [.. Judging.Select(name => ((System.Windows.Media.SolidColorBrush)_window.FindResource(name)).Color)];

        var frame = new System.Windows.Media.Imaging.RenderTargetBitmap((int)_view.ActualWidth, (int)_view.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        frame.Render(_view);
        int[] pixels = new int[frame.PixelWidth * frame.PixelHeight];
        frame.CopyPixels(pixels, frame.PixelWidth * 4, 0);
        HashSet<int> used = [.. pixels];
        Assert.That(used, Has.Count.GreaterThan(5), "something was drawn");
        Assert.That(judging.Where(c => used.Contains(unchecked((int)0xFF000000) | (c.R << 16) | (c.G << 8) | c.B)), Is.Empty);
    }

    [Test]
    public void EverythingHasAUniqueNameWorksWithTheKeyboardAndFitsWithLargeText()
    {
        _window.FontSize = 24;
        _window.Width = 640;
        _view.Show([.. Cards(), Cards()[0] with { Key = "other", Module = "7E9, usually the gearbox" }], "one", Lexus);
        _window.UpdateLayout();

        Control[] controls = [.. _view.Cards.SelectMany(static c => new Control[] { c.OpenButton, c.FavouriteButton, c.CompareBox })];
        Assert.Multiple(() =>
        {
            Assert.That(controls.Select(AutomationProperties.GetName), Is.Unique.And.All.Not.Empty);
            Assert.That(controls.Where(static c => !c.Focusable || !c.IsTabStop), Is.Empty);
            foreach (SensorCardView card in _view.Cards)
            {
                Assert.That(card.TransformToAncestor(_view).Transform(new Point(card.ActualWidth, 0)).X, Is.LessThanOrEqualTo(_view.ActualWidth), card.Card.Name);
                Assert.That(All<TextBlock>(card).Where(static t => t.TextWrapping == TextWrapping.NoWrap && t.TextTrimming != TextTrimming.None), Is.Empty);
            }
        });
    }

    private static SensorCard[] Cards() =>
    [
        New("speed", "Engine speed", SensorGroup.Engine, (0, 800), (1, 900)),
        New("coolant", "Coolant temperature", SensorGroup.Temperature, (0, 80), (1, 85)) with { Unit = "°C" },
        New("oil", "Engine oil temperature", SensorGroup.Temperature) with { WhyNoValue = "Asked, but no answer." },
    ];

    private static SensorCard New(string signal, string name, SensorGroup group, params (double Time, double Value)[] values)
    {
        double[] numbers = [.. values.Select(static v => v.Value)];
        bool any = numbers.Length > 0;
        SignalChartProjection Graph(int part) => new(
            signal, name, "7E8", 1, part, [1], "s", "rpm",
            any ? [new SignalChartSegmentRun([.. values.Select(static v => new SignalChartPoint(v.Time, v.Value, null, 0, $"Seg #1 | {v.Time} s | {v.Value} rpm"))])] : [],
            [], [], 0, any ? values[^1].Time : 1, any ? numbers.Min() : 0, any ? numbers.Max() : 1, numbers.Length, false, any ? null : "nothing");
        string? Text(double? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new SensorCard(
            signal, signal, name, null, group, any ? Text(numbers[^1]) : null, "rpm", any ? Text(numbers.Min()) : null, any ? Text(numbers.Max()) : null,
            null, null, Graph(1), any ? null : "There are not enough values with a time for a graph.")
        {
            GraphOfPart = Graph,
        };
    }

    private SensorCardView Card(string signal) => _view.Cards.First(c => c.Card.SignalId == signal);

    private string[] Visible() => [.. _view.Cards.Select(static c => c.Card.SignalId)];

    private string[] Groups() =>
        [.. All<TextBlock>(_view).Where(static t => AutomationProperties.GetHeadingLevel(t) == AutomationHeadingLevel.Level2 && t.IsVisible).Select(static t => t.Text)];

    private TelemetryChartControl[] Charts() => [.. All<TelemetryChartControl>(_view)];

    private static string[] Words(DependencyObject root) => [.. All<TextBlock>(root).Select(static t => t.Text)];

    private static IEnumerable<T> All<T>(DependencyObject root) => LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
        .SelectMany(static child => (child is T found ? (IEnumerable<T>)[found] : []).Concat(All<T>(child)));

    private static void Click(ButtonBase button)
    {
        Assert.That(button.IsEnabled, Is.True, AutomationProperties.GetName(button));
        if (button is ToggleButton toggle)
        {
            toggle.IsChecked = toggle.IsChecked != true;
        }

        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }
}
