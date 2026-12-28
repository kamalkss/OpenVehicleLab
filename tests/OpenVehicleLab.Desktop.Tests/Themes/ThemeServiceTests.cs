using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Desktop.Themes;
using ThemeMode = OpenVehicleLab.Desktop.Themes.ThemeMode;

namespace OpenVehicleLab.Desktop.Tests.Themes;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ThemeServiceTests
{
    private static readonly string[] RequiredKeys =
    [
        "Page", "Surface", "Line", "ControlLine", "Hover", "Ink", "Muted", "Teal", "TealDeep", "TealSoft",
        "Focus", "FocusSoft", "Caution", "CautionSoft", "CautionLine", "Good", "GoodSoft", "GoodLine",
        "Fault", "Info", "InfoSoft", "InfoLine",
        "SurfaceElevated", "SurfaceRecessed", "GridLineSubtle",
        "StateValid", "StateStale", "StateStaleSoft", "StateMissing", "StateMissingHatch", "StateUnsupported",
        "StateUndecoded", "FaultSoft", "FaultLine",
        "OriginSynthetic", "OriginSyntheticSoft", "OriginImport", "OriginImportSoft", "OriginPhysical",
        "OriginPhysicalSoft",
        "Series1", "Series2", "Series3", "Series4", "GapMarker", "InvalidMarker",
    ];

    private string _directory = string.Empty;

    private string PreferencesPath => Path.Combine(_directory, "ui-preferences.json");

    [SetUp]
    public void CreateDirectory()
    {
        _ = Application.Current; // registers the pack URI scheme without creating an Application
        _directory = Path.Combine(Path.GetTempPath(), "ovl-theme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void BothThemesDefineExactlyTheSameRequiredKeys()
    {
        string[] light = Keys(Tokens("Light"));
        string[] dark = Keys(Tokens("Dark"));

        Assert.That(dark, Is.EqualTo(light));
        Assert.That(light, Is.SupersetOf(RequiredKeys));
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void EveryTokenIsAFrozenSolidBrush(string theme)
    {
        ResourceDictionary tokens = Tokens(theme);

        foreach (string key in Keys(tokens))
        {
            Assert.That(tokens[key], Is.InstanceOf<SolidColorBrush>(), key);
            Assert.That(((SolidColorBrush)tokens[key]).IsFrozen, Is.True, key);
        }
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void NoTokenIsVioletOrLavender(string theme)
    {
        ResourceDictionary tokens = Tokens(theme);

        foreach (string key in Keys(tokens))
        {
            Color c = ((SolidColorBrush)tokens[key]).Color;
            var drawing = System.Drawing.Color.FromArgb(c.R, c.G, c.B);
            bool violet = drawing.GetSaturation() > 0.15 && drawing.GetHue() is > 235 and < 330;
            Assert.That(violet, Is.False, $"{key} {c}");
        }
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void TextMeetsWcagContrast(string theme)
    {
        ResourceDictionary tokens = Tokens(theme);
        (string Text, string Background)[] pairs =
        [
            ("Ink", "Page"), ("Ink", "Surface"), ("Muted", "Page"), ("Muted", "Surface"),
            // Pairs the shipped styles also put together.
            ("Ink", "SurfaceRecessed"), ("Muted", "Hover"), ("OnTeal", "Teal"), ("OnTeal", "TealDeep"),
            ("Teal", "Surface"), ("TealDeep", "TealSoft"), ("Caution", "CautionSoft"), ("Good", "GoodSoft"),
            ("Info", "InfoSoft"), ("Fault", "CautionSoft"), ("Fault", "FaultSoft"),
            ("OriginSynthetic", "OriginSyntheticSoft"), ("OriginImport", "OriginImportSoft"),
            ("OriginPhysical", "OriginPhysicalSoft"), ("StateStale", "StateStaleSoft"),
        ];

        foreach ((string text, string background) in pairs)
        {
            double ratio = Contrast(Colour(tokens, text), Colour(tokens, background));
            Assert.That(ratio, Is.GreaterThanOrEqualTo(4.5), $"{theme}: {text} on {background} is {ratio:F2}");
        }
    }

    [Test]
    public void SwitchingThemesUpdatesStyledElementsAndKeepsOneTokenDictionary()
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(Load("Workbench.xaml"));
        resources.MergedDictionaries.Add(Load("Themes/LightTokens.xaml"));
        var card = new Border { Resources = resources };
        card.Style = (Style)card.FindResource("Card");
        var service = new ThemeService(resources, PreferencesPath);
        Color light = Colour(Tokens("Light"), "Surface");
        Color dark = Colour(Tokens("Dark"), "Surface");

        Assert.That(((SolidColorBrush)card.Background).Color, Is.EqualTo(light));

        service.Apply(ThemeMode.Dark);
        Assert.That(((SolidColorBrush)card.Background).Color, Is.EqualTo(dark));
        Assert.That(service.Current, Is.EqualTo(ThemeMode.Dark));

        service.Apply(ThemeMode.Light);
        Assert.That(((SolidColorBrush)card.Background).Color, Is.EqualTo(light));
        Assert.That(service.Current, Is.EqualTo(ThemeMode.Light));
        Assert.That(resources.MergedDictionaries, Has.Count.EqualTo(2));
    }

    [TestCase("Rail")]
    [TestCase(null)]
    public void TextInsideTabsFollowsTheThemeInk(string? styleKey)
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(Load("Workbench.xaml"));
        resources.MergedDictionaries.Add(Load("Themes/DarkTokens.xaml"));
        var text = new TextBlock { Text = "heading" };
        var tabs = new TabControl { Resources = resources };
        tabs.Items.Add(new TabItem { Header = "Screen", Content = text });
        if (styleKey is not null)
        {
            tabs.Style = (Style)tabs.FindResource(styleKey);
        }

        tabs.Measure(new Size(400, 300));
        tabs.Arrange(new Rect(0, 0, 400, 300));
        tabs.UpdateLayout();

        Assert.That(((SolidColorBrush)text.Foreground).Color, Is.EqualTo(Colour(Tokens("Dark"), "Ink")));
    }

    [Test]
    public void SelectedTableCellTextFollowsTheThemeInk()
    {
        var resources = new ResourceDictionary();
        resources.MergedDictionaries.Add(Load("Workbench.xaml"));
        resources.MergedDictionaries.Add(Load("Themes/DarkTokens.xaml"));
        var cell = new DataGridCell { Resources = resources };
        cell.Measure(new Size(100, 30));

        cell.IsSelected = true;

        Assert.That(((SolidColorBrush)cell.Foreground).Color, Is.EqualTo(Colour(Tokens("Dark"), "Ink")));
    }

    [Test]
    public void SavedChoiceIsReadBackAndNothingElseIsStored()
    {
        var service = new ThemeService(new ResourceDictionary(), PreferencesPath);

        Assert.That(service.TrySavePreference(ThemeMode.Dark), Is.True);

        Assert.That(service.LoadPreference(), Is.EqualTo(ThemeMode.Dark));
        Assert.That(File.ReadAllText(PreferencesPath), Is.EqualTo("{\"theme\":\"Dark\"}"));
        Assert.That(Directory.GetFiles(_directory), Has.Length.EqualTo(1));
    }

    [Test]
    public void MissingPreferenceFileMeansLight() =>
        Assert.That(new ThemeService(new ResourceDictionary(), PreferencesPath).LoadPreference(), Is.EqualTo(ThemeMode.Light));

    [TestCase("{ not json")]
    [TestCase("")]
    [TestCase("[]")]
    [TestCase("{\"theme\":7}")]
    [TestCase("{\"theme\":\"1\"}")]
    [TestCase("{\"theme\":\"Purple\"}")]
    public void MalformedPreferenceFileFallsBackToLight(string content)
    {
        File.WriteAllText(PreferencesPath, content);

        Assert.That(new ThemeService(new ResourceDictionary(), PreferencesPath).LoadPreference(), Is.EqualTo(ThemeMode.Light));
    }

    [Test]
    public void UnwritablePreferencePathReportsFailureWithoutThrowing()
    {
        Directory.CreateDirectory(PreferencesPath); // a folder where the file should be
        var service = new ThemeService(new ResourceDictionary(), PreferencesPath);

        Assert.That(service.TrySavePreference(ThemeMode.Dark), Is.False);
        Assert.That(service.LoadPreference(), Is.EqualTo(ThemeMode.Light));
        Assert.That(Directory.GetFiles(_directory), Is.Empty);
    }

    private static ResourceDictionary Load(string path) =>
        new() { Source = new Uri("/OpenVehicleLab.Desktop;component/" + path, UriKind.Relative) };

    private static ResourceDictionary Tokens(string theme) => Load($"Themes/{theme}Tokens.xaml");

    private static string[] Keys(ResourceDictionary dictionary) =>
        dictionary.Keys.Cast<string>().Order(StringComparer.Ordinal).ToArray();

    private static Color Colour(ResourceDictionary tokens, string key) => ((SolidColorBrush)tokens[key]).Color;

    private static double Contrast(Color a, Color b)
    {
        double first = Luminance(a);
        double second = Luminance(b);
        return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
    }
}
