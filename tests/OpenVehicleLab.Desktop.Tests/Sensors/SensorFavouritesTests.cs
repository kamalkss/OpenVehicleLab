using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Desktop.Sensors;

namespace OpenVehicleLab.Desktop.Tests.Sensors;

/// <summary>Favourites are kept per car, and a bad file never stops the app.</summary>
[TestFixture]
public sealed class SensorFavouritesTests
{
    private const string Lexus = "lexus-is250-2011";
    private const string Honda = "honda-crv-2015";
    private string _directory = string.Empty;

    private string File => Path.Combine(_directory, "sub", "favourites.json");

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("ovl-fav-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void EachCarKeepsItsOwnFavourites()
    {
        Assert.That(new SensorFavourites(File).TrySet(Lexus, "obd.engine_speed", true), Is.True);
        Assert.That(new SensorFavourites(File).TrySet(Honda, "obd.coolant_temp", true), Is.True);

        var again = new SensorFavourites(File);
        Assert.Multiple(() =>
        {
            Assert.That(again.Contains(Lexus, "obd.engine_speed"), Is.True);
            Assert.That(again.Contains(Lexus, "obd.coolant_temp"), Is.False);
            Assert.That(again.Contains(Honda, "obd.coolant_temp"), Is.True);
            Assert.That(again.Contains(null, "obd.coolant_temp"), Is.False);
        });
        Assert.That(again.TrySet(Lexus, "obd.engine_speed", false), Is.True);
        Assert.That(new SensorFavourites(File).Contains(Lexus, "obd.engine_speed"), Is.False);
        Assert.That(new SensorFavourites(File).Contains(Honda, "obd.coolant_temp"), Is.True);
    }

    [TestCase("not json")]
    [TestCase("[1,2]")]
    [TestCase("{\"lexus-is250-2011\":\"obd.engine_speed\"}")]
    [TestCase("{\"lexus-is250-2011\":[null,3]}")]
    [TestCase("null")]
    public void ADamagedFileMeansNoFavourites(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        System.IO.File.WriteAllText(File, text);

        var favourites = new SensorFavourites(File);
        Assert.That(favourites.Contains(Lexus, "obd.engine_speed"), Is.False);
        Assert.That(favourites.TrySet(Lexus, "obd.engine_speed", true), Is.True);
        Assert.That(new SensorFavourites(File).Contains(Lexus, "obd.engine_speed"), Is.True);
    }

    [Test]
    public void AFileThatCannotBeWrittenIsReportedAndTheChoiceStillWorksNow()
    {
        Directory.CreateDirectory(File); // A folder with the name of the file.

        var favourites = new SensorFavourites(File);
        Assert.That(favourites.TrySet(Lexus, "obd.engine_speed", true), Is.False);
        Assert.That(favourites.Contains(Lexus, "obd.engine_speed"), Is.True);
    }

    [Test]
    public void WithoutAFileNothingIsWritten()
    {
        var favourites = new SensorFavourites(null);
        Assert.That(favourites.TrySet(null, "obd.engine_speed", true), Is.True);
        Assert.That(favourites.Contains(null, "obd.engine_speed"), Is.True);
    }
}
