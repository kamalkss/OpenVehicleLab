using System.IO;
using System.Windows;
using NUnit.Framework;
using OpenVehicleLab.Desktop.Themes;
using ThemeMode = OpenVehicleLab.Desktop.Themes.ThemeMode;

namespace OpenVehicleLab.Desktop.Tests.Themes;

/// <summary>The theme and the view share one file, and saving one must keep the other.</summary>
[TestFixture]
public sealed class UiPreferencesTests
{
    private string _directory = string.Empty;

    private string FilePath => Path.Combine(_directory, "ui-preferences.json");

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("ovl-prefs-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void TheFirstStartIsSimple() => Assert.That(new UiPreferences(FilePath).View, Is.EqualTo(ViewMode.Simple));

    [Test]
    public void AnOldFileWithOnlyAThemeStillOpens()
    {
        File.WriteAllText(FilePath, "{\"theme\":\"Dark\"}");

        var saved = new UiPreferences(FilePath);

        Assert.That(saved.Theme, Is.EqualTo(ThemeMode.Dark));
        Assert.That(saved.View, Is.EqualTo(ViewMode.Simple));
    }

    [Test]
    public void SavingOneChoiceKeepsTheOther()
    {
        var saved = new UiPreferences(FilePath);
        var themes = new ThemeService(new ResourceDictionary(), FilePath);

        Assert.That(themes.TrySavePreference(ThemeMode.Dark), Is.True);
        Assert.That(saved.TrySave(ViewMode.Expert), Is.True);
        Assert.That((themes.LoadPreference(), saved.View), Is.EqualTo((ThemeMode.Dark, ViewMode.Expert)));

        Assert.That(themes.TrySavePreference(ThemeMode.Light), Is.True);
        Assert.That((themes.LoadPreference(), saved.View), Is.EqualTo((ThemeMode.Light, ViewMode.Expert)));
        Assert.That(File.ReadAllText(FilePath), Is.EqualTo("{\"theme\":\"Light\",\"view\":\"Expert\"}"), "nothing else is stored");
    }

    [TestCase("{ not json")]
    [TestCase("[]")]
    [TestCase("{\"view\":1,\"theme\":\"Dark\"}")]
    [TestCase("{\"view\":\"1\"}")]
    [TestCase("{\"view\":\"Wizard\"}")]
    public void ADamagedChoiceMeansSimpleAndCanBeReplaced(string content)
    {
        File.WriteAllText(FilePath, content);
        var saved = new UiPreferences(FilePath);

        Assert.That(saved.View, Is.EqualTo(ViewMode.Simple));
        Assert.That(saved.TrySave(ViewMode.Expert), Is.True);
        Assert.That(saved.View, Is.EqualTo(ViewMode.Expert));
    }
}
