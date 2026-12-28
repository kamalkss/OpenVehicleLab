using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;

namespace OpenVehicleLab.Core.Tests.Diagnostics.GuidedTests;

[TestFixture]
public sealed class GuidedTextAndStoreTests
{
    private const string Car = "lexus-is250-2011";
    private string _directory = string.Empty;

    private LocalGuidedTestStore Store => new(Path.Combine(_directory, "guided-tests.json"));

    [SetUp]
    public void CreateDirectory() => _directory = Directory.CreateTempSubdirectory("ovl-guided-").FullName;

    [TearDown]
    public void DeleteDirectory() => Directory.Delete(_directory, recursive: true);

    [Test]
    public void TheTextShowsNumbersAndEarlierOnesButNoJudgement()
    {
        string text = GuidedTestText.Describe(Voltage(25, 14.1m), [Voltage(20, 13.9m), Voltage(12, 14.2m) with { WhyInconclusive = "Stopped." }]);

        Assert.That(text, Does.Contain("Engine running, nothing extra on").And.Contain("Voltage at the engine computer: 14.1 V (from 14.1 to 14.1, 5 values)")
            .And.Contain("EARLIER").And.Contain("20 Dec 2026").And.Contain("13.9 V").And.Not.Contain("12 Dec"));
        foreach (string judgement in new[] { "good", "bad", "normal", "too high", "too low", "healthy", "fault" })
        {
            Assert.That(text, Does.Not.Contain(judgement).IgnoreCase);
        }
    }

    [Test]
    public void AnInconclusiveResultSaysWhyFirst()
    {
        string text = GuidedTestText.Describe(Voltage(25, 14.1m) with { WhyInconclusive = "You said you could not do step 2." }, []);

        Assert.That(text, Does.StartWith("INCONCLUSIVE: You said you could not do step 2."));
    }

    [Test]
    [Category("Slow")]
    public void ResultsAreKeptPerCarAndAFullFileDropsNothing()
    {
        Store.Add(Voltage(25, 14.1m));
        Store.Add(Voltage(24, 14.0m) with { CarId = "honda-crv-2015" });
        Assert.That(Store.Load(Car, "charging").Single().Steps[0].Values[0].Mean, Is.EqualTo(14.1m));
        Assert.That(Store.Load(Car, "warm-up"), Is.Empty);

        for (int i = 2; i < LocalGuidedTestStore.MaxResults; i++)
        {
            Store.Add(Voltage(20, 14m));
        }

        LocalContextStorageException full = Assert.Throws<LocalContextStorageException>(() => Store.Add(Voltage(26, 12m)))!;
        Assert.That(full.ErrorKind, Is.EqualTo(LocalContextStorageErrorKind.Full));
        Assert.That(Store.Load(Car, "charging"), Has.Count.EqualTo(LocalGuidedTestStore.MaxResults - 1));
    }

    private static GuidedTestResult Voltage(int day, decimal volts) => new(
        "charging", Car, new DateTimeOffset(2026, 12, day, 14, 0, 0, TimeSpan.Zero), null,
        [new GuidedStepResult("Engine running, nothing extra on", [new GuidedValue("obd.control_module_voltage", "Voltage at the engine computer", "V", volts, volts, volts, 5)])],
        []);
}
