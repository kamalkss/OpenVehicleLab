using System.Collections.Immutable;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NUnit.Framework;
using OpenVehicleLab.Desktop.Controls.Instruments;

namespace OpenVehicleLab.Desktop.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class InstrumentReadoutTileTests
{
    private const string Dash = "—";

    private static readonly InstrumentVisualState[] ValuelessStates =
    [
        InstrumentVisualState.Missing,
        InstrumentVisualState.Timeout,
        InstrumentVisualState.Error,
        InstrumentVisualState.Unsupported,
    ];

    [SetUp]
    public void RegisterPackScheme() => _ = Application.Current;

    [TestCase("0")]
    [TestCase("0.00")]
    public void ValidZeroIsShownAsAValueAndNotAsMissing(string zero)
    {
        InstrumentReadoutTile valid = Tile(new(InstrumentVisualState.Valid, "Engine Speed", zero, "rpm"));
        InstrumentReadoutTile missing = Tile(new(InstrumentVisualState.Missing, "Engine Speed", unit: "rpm"));

        Assert.That(valid.ValueText.Text, Is.EqualTo(zero));
        Assert.That(valid.UnitText.Text, Is.EqualTo("rpm"));
        Assert.That(valid.Hatch.Visibility, Is.Not.EqualTo(Visibility.Visible));
        Assert.That(missing.ValueText.Text, Is.EqualTo(Dash));
        Assert.That(missing.Hatch.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(valid.Badge.Caption.Text, Is.EqualTo("VALID"));
        Assert.That(missing.Badge.Caption.Text, Is.EqualTo("MISSING"));
    }

    [TestCaseSource(nameof(ValuelessStates))]
    public void StatesWithoutAValueRefuseOne(object boxed)
    {
        var state = (InstrumentVisualState)boxed;
        foreach (string sentinel in new[] { "0", "-1", "NaN", "", Dash })
        {
            Assert.That(
                () => new InstrumentReadingModel(state, "Coolant", sentinel),
                Throws.ArgumentException,
                $"{state} accepted '{sentinel}'");
        }
    }

    [TestCaseSource(nameof(ValuelessStates))]
    public void StatesWithoutAValueShowADashAndNoDigits(object boxed)
    {
        var state = (InstrumentVisualState)boxed;
        InstrumentReadoutTile tile = Tile(new(state, "Coolant", unit: "degC"));

        Assert.That(tile.ValueText.Text, Is.EqualTo(Dash));
        Assert.That(tile.UnitText.Text, Is.Empty);
        Assert.That(tile.Badge.Caption.Text, Is.EqualTo(state.ToString().ToUpperInvariant()));
        Assert.That(AutomationProperties.GetName(tile), Does.Not.Match("[0-9]"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase(Dash)]
    [TestCase("NaN")]
    [TestCase("-Infinity")]
    public void ValidAndStaleNeedARealValue(string? value)
    {
        Assert.That(() => new InstrumentReadingModel(InstrumentVisualState.Valid, "Speed", value), Throws.ArgumentException);
        Assert.That(
            () => new InstrumentReadingModel(InstrumentVisualState.Stale, "Speed", value, age: TimeSpan.FromSeconds(2)),
            Throws.ArgumentException);
    }

    [Test]
    public void OutOfPlaceAgeAndPayloadAreRejected()
    {
        ImmutableArray<byte> bytes = [0x14];

        Assert.That(() => new InstrumentReadingModel(InstrumentVisualState.Stale, "A", "1"), Throws.ArgumentException);
        Assert.That(
            () => new InstrumentReadingModel(InstrumentVisualState.Stale, "A", "1", age: TimeSpan.FromSeconds(-1)),
            Throws.InstanceOf<ArgumentOutOfRangeException>());
        Assert.That(
            () => new InstrumentReadingModel(InstrumentVisualState.Valid, "A", "1", age: TimeSpan.FromSeconds(1)),
            Throws.ArgumentException);
        Assert.That(
            () => new InstrumentReadingModel(InstrumentVisualState.Valid, "A", "1", rawPayload: bytes),
            Throws.ArgumentException);
        Assert.That(() => new InstrumentReadingModel(InstrumentVisualState.Undecoded, "A"), Throws.ArgumentException);
        Assert.That(
            () => new InstrumentReadingModel(InstrumentVisualState.Undecoded, "A", "20", rawPayload: bytes),
            Throws.ArgumentException);
        Assert.That(
            () => new InstrumentReadingModel((InstrumentVisualState)99, "A"),
            Throws.InstanceOf<ArgumentOutOfRangeException>());
        Assert.That(() => new InstrumentReadingModel(InstrumentVisualState.Missing, " "), Throws.ArgumentException);
    }

    [Test]
    public void UndecodedShowsRawHexAndItsLabel()
    {
        InstrumentReadoutTile tile = Tile(new(InstrumentVisualState.Undecoded, "DID F190", rawPayload: [0x14, 0x2A]));
        InstrumentReadoutTile longer = Tile(new(InstrumentVisualState.Undecoded, "DID F190", rawPayload: [1, 2, 3, 4, 5]));

        Assert.That(tile.ValueText.Text, Is.EqualTo("0x14 0x2A"));
        Assert.That(longer.ValueText.Text, Is.EqualTo("0x01 0x02 0x03 0x04 …"));
        Assert.That(tile.Badge.Caption.Text, Is.EqualTo("UNDECODED"));
    }

    [Test]
    public void StaleKeepsTheLastValueAndShowsItsAge()
    {
        InstrumentReadoutTile tile = Tile(new(InstrumentVisualState.Stale, "Speed", "62", "km/h", TimeSpan.FromSeconds(4.8)));

        Assert.That(tile.ValueText.Text, Is.EqualTo("62"));
        Assert.That(tile.UnitText.Text, Is.EqualTo("km/h"));
        Assert.That(tile.AgeText.Text, Is.EqualTo("Stale • 4.8s"));
        Assert.That(tile.AgeChip.Visibility, Is.EqualTo(Visibility.Visible));
        Assert.That(tile.Badge.Caption.Text, Is.EqualTo("STALE"));
    }

    [TestCase(59.96, "Stale • 1m 00s")]
    [TestCase(125, "Stale • 2m 05s")]
    [TestCase(3720, "Stale • 1h 02m")]
    public void LongAgesStayShort(double seconds, string expected) =>
        Assert.That(
            new InstrumentReadingModel(InstrumentVisualState.Stale, "A", "1", age: TimeSpan.FromSeconds(seconds)).AgeLabel,
            Is.EqualTo(expected));

    [TestCase(InstrumentVisualState.Valid, "Speed: 62 km/h, valid")]
    [TestCase(InstrumentVisualState.Stale, "Speed: 62 km/h, stale, 4.8s old")]
    [TestCase(InstrumentVisualState.Missing, "Speed: no value, missing")]
    [TestCase(InstrumentVisualState.Timeout, "Speed: no value, timeout")]
    [TestCase(InstrumentVisualState.Error, "Speed: no value, error")]
    [TestCase(InstrumentVisualState.Unsupported, "Speed: no value, unsupported")]
    [TestCase(InstrumentVisualState.Undecoded, "Speed: raw bytes 0x14, undecoded")]
    public void ScreenReadersGetTheWholeReading(object boxed, string expected)
    {
        var state = (InstrumentVisualState)boxed;
        InstrumentReadoutTile tile = Tile(Sample(state));

        Assert.That(AutomationProperties.GetName(tile), Is.EqualTo(expected));
        Assert.That(AutomationProperties.GetName(tile.Badge), Is.EqualTo("State: " + state));
    }

    [Test]
    public void ATileWithoutAReadingClaimsNoValue()
    {
        var tile = new InstrumentReadoutTile();

        Assert.That(tile.ValueText.Text, Is.EqualTo(Dash));
        Assert.That(tile.Badge.Caption.Text, Is.EqualTo("MISSING"));
        Assert.That(AutomationProperties.GetName(tile), Is.Not.Empty);
    }

    [Test]
    public void EveryStateHasItsOwnGlyphAndCaption()
    {
        InstrumentStateBadge[] badges = Enum.GetValues<InstrumentVisualState>()
            .Select(static state => new InstrumentStateBadge { State = state })
            .ToArray();

        Assert.That(badges.Select(static b => b.Glyph.Data.ToString(System.Globalization.CultureInfo.InvariantCulture)), Is.Unique);
        Assert.That(badges.Select(static b => b.Caption.Text), Is.Unique);
        Assert.That(badges.Select(static b => b.Glyph.StrokeThickness), Is.All.EqualTo(1.5));
    }

    [TestCase("Light")]
    [TestCase("Dark")]
    public void TextStaysReadableInBothThemes(string theme)
    {
        foreach (InstrumentVisualState state in Enum.GetValues<InstrumentVisualState>())
        {
            InstrumentReadoutTile tile = Tile(Sample(state), theme);
            Color tileFill = Colour(tile.Frame.Fill);

            AssertReadable(Colour(tile.LabelText.Foreground), tileFill, $"{theme} {state} label");
            AssertReadable(Colour(tile.ValueText.Foreground), tileFill, $"{theme} {state} value");
            AssertReadable(Colour(tile.Badge.Caption.Foreground), Colour(tile.Badge.Chip.Background), $"{theme} {state} badge");
            if (state == InstrumentVisualState.Stale)
            {
                AssertReadable(Colour(tile.AgeText.Foreground), Colour(tile.AgeChip.Background), $"{theme} age");
            }
        }
    }

    [Test]
    public void SwitchingThemeRepaintsAnExistingTile()
    {
        InstrumentReadoutTile tile = Tile(Sample(InstrumentVisualState.Missing));
        Color light = Colour(tile.Frame.Fill);

        tile.Resources.MergedDictionaries[0] = Tokens("Dark");

        Assert.That(Colour(tile.Frame.Fill), Is.Not.EqualTo(light));
        Assert.That(Colour(tile.Hatch.Fill), Is.EqualTo(((SolidColorBrush)Tokens("Dark")["StateMissingHatch"]).Color));
    }

    [Test]
    public void OnlyUnsupportedHasADashedFrame()
    {
        foreach (InstrumentVisualState state in Enum.GetValues<InstrumentVisualState>())
        {
            bool dashed = Tile(Sample(state)).Frame.StrokeDashArray is { Count: > 0 };
            Assert.That(dashed, Is.EqualTo(state == InstrumentVisualState.Unsupported), state.ToString());
        }
    }

    [Test]
    public void ChangingDigitsOrStateMovesNothing()
    {
        InstrumentReadoutTile tile = Tile(new(InstrumentVisualState.Valid, "Speed", "1", "km/h"));
        (Size Size, Point Unit) first = Layout(tile);

        foreach (InstrumentReadingModel reading in new[]
        {
            new InstrumentReadingModel(InstrumentVisualState.Valid, "Speed", "8888888", "km/h"),
            new InstrumentReadingModel(InstrumentVisualState.Stale, "Speed", "-123456789012.345", "km/h", TimeSpan.FromHours(30)),
            new InstrumentReadingModel(InstrumentVisualState.Missing, "A much longer signal name that cannot fit the tile", unit: "km/h"),
        })
        {
            tile.Reading = reading;
            Assert.That(Layout(tile), Is.EqualTo(first), reading.Label);
        }

        Assert.That(tile.ValueText.TextTrimming, Is.EqualTo(TextTrimming.None), "a number must never be cut off");
        Assert.That(System.Windows.Documents.Typography.GetNumeralAlignment(tile.ValueText), Is.EqualTo(FontNumeralAlignment.Tabular));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void StateFadeFollowsTheReducedMotionSetting(bool animationAllowed)
    {
        InstrumentReadoutTile tile = Tile(Sample(InstrumentVisualState.Valid));
        tile.IsAnimationAllowed = () => animationAllowed;

        tile.Reading = Sample(InstrumentVisualState.Timeout);

        Assert.That(tile.ValueSlot.HasAnimatedProperties, Is.EqualTo(animationAllowed));
    }

    [Test]
    public void ANewValueInTheSameStateDoesNotFade()
    {
        InstrumentReadoutTile tile = Tile(Sample(InstrumentVisualState.Valid));
        tile.IsAnimationAllowed = static () => true;

        tile.Reading = new(InstrumentVisualState.Valid, "Speed", "63", "km/h");

        Assert.That(tile.ValueSlot.HasAnimatedProperties, Is.False);
    }

    private static InstrumentReadingModel Sample(InstrumentVisualState state) => state switch
    {
        InstrumentVisualState.Valid => new(state, "Speed", "62", "km/h"),
        InstrumentVisualState.Stale => new(state, "Speed", "62", "km/h", TimeSpan.FromSeconds(4.8)),
        InstrumentVisualState.Undecoded => new(state, "Speed", rawPayload: [0x14]),
        _ => new(state, "Speed", unit: "km/h"),
    };

    private static ResourceDictionary Tokens(string theme) =>
        new() { Source = new Uri($"/OpenVehicleLab.Desktop;component/Themes/{theme}Tokens.xaml", UriKind.Relative) };

    private static InstrumentReadoutTile Tile(InstrumentReadingModel reading, string theme = "Light")
    {
        var tile = new InstrumentReadoutTile();
        tile.Resources.MergedDictionaries.Add(Tokens(theme));
        tile.Reading = reading;
        return tile;
    }

    private static (Size Size, Point Unit) Layout(InstrumentReadoutTile tile)
    {
        tile.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        tile.Arrange(new Rect(tile.DesiredSize));
        tile.UpdateLayout();
        return (tile.DesiredSize, tile.UnitText.TranslatePoint(default, tile));
    }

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
