using System.Collections.Immutable;
using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Writing a limits.json. Every limit here is invented.</summary>
[TestFixture]
public sealed class RuleThresholdPackWriterTests
{
    private string _folder = string.Empty;

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("ovl-limits-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void AWrittenFileLoadsAgainAndIsTheSameInEveryCulture()
    {
        RuleThresholdPack pack = Pack(Limit("min_running_voltage", 13.25m), Limit("max_running_voltage", 15m));
        CultureInfo before = CultureInfo.CurrentCulture;
        string german;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            german = RuleThresholdPackWriter.Write(pack);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }

        RuleThresholdPackLoadResult loaded = RuleThresholdPackLoader.LoadFromJson(german);

        Assert.That(loaded.Errors, Is.Empty);
        Assert.That(loaded.Pack.Thresholds, Is.EqualTo(pack.Thresholds));
        Assert.That(german, Is.EqualTo(RuleThresholdPackWriter.Write(pack)).And.Contain("13.25").And.Not.Contain("\r"));
    }

    [TestCase("", "page 1", 13, "V", "source")]
    [TestCase("Invented", " ", 13, "V", "citation")]
    [TestCase("Invented", "page 1", 0, "V", "above zero")]
    [TestCase("Invented", "page 1", 13, "kPa", "not in V")]
    public void AnInvalidLimitIsNeverWritten(string source, string citation, int value, string unit, string why)
    {
        RuleThresholdPack pack = Pack(new RuleThresholdSpec("R8", "min_running_voltage", value, unit, source, citation));

        Assert.That(() => RuleThresholdPackWriter.Write(pack), Throws.InvalidOperationException.With.Message.Contains(why));
    }

    [Test]
    public void AnEmptyPackOrALowestAtTheHighestIsNeverWritten()
    {
        Assert.That(() => RuleThresholdPackWriter.Write(RuleThresholdPack.Empty), Throws.InvalidOperationException);
        Assert.That(
            () => RuleThresholdPackWriter.Write(Pack(Limit("min_running_voltage", 15m), Limit("max_running_voltage", 15m))),
            Throws.InvalidOperationException.With.Message.Contains("must be below"));
    }

    [Test]
    public void ARefusedSaveLeavesTheOldFileAndNoStagingFile()
    {
        string path = Path.Combine(_folder, "car", "limits.json");
        RuleThresholdPackFileWriter.Write(path, Pack(Limit("min_running_voltage", 13m)));
        string before = File.ReadAllText(path);

        Assert.That(() => RuleThresholdPackFileWriter.Write(path, RuleThresholdPack.Empty), Throws.InvalidOperationException);

        Assert.That(File.ReadAllText(path), Is.EqualTo(before));
        Assert.That(Directory.GetFiles(Path.GetDirectoryName(path)!), Has.Length.EqualTo(1));
    }

    [Test]
    public void ASaveReplacesTheOldFile()
    {
        string path = Path.Combine(_folder, "limits.json");
        RuleThresholdPackFileWriter.Write(path, Pack(Limit("min_running_voltage", 13m)));
        RuleThresholdPackFileWriter.Write(path, Pack(Limit("min_running_voltage", 12.5m)));

        Assert.That(RuleThresholdPackLoader.LoadFromFile(path).Pack.Thresholds.Single().Value, Is.EqualTo(12.5m));
        Assert.That(Directory.GetFiles(_folder), Has.Length.EqualTo(1));
    }

    private static RuleThresholdPack Pack(params RuleThresholdSpec[] limits) => new(limits.ToImmutableArray());

    private static RuleThresholdSpec Limit(string name, decimal value) => new("R8", name, value, "V", "Invented Handbook", "page 1");
}
