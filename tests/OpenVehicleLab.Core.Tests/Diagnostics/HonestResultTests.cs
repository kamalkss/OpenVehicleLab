using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-72: results never look better or surer than the car's replies.</summary>
[TestFixture]
public sealed class HonestResultTests
{
    private static DiagnosticInvestigationReport Investigate(params DiagnosticResponseEnvelope[] replies) =>
        OfflineDiagnosticInvestigator.Investigate(VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: replies);

    private static DiagnosticSensorCatalogRow Row(DiagnosticInvestigationReport report, byte pid) =>
        DiagnosticSensorCatalogBuilder.Build(report).Single(r => r.ParameterId == pid && r.SourceEcu == "7E8" && r.ObservationCount > 0);

    [TestCase(0x0A)]
    [TestCase(0x39)]
    public void AnAllZeroSelfTestIsNotAResult(byte unitId)
    {
        string text = ObdSelfTestText.Describe(new("7E8", 1, 0x81, unitId, 0, 0, 0, "46"));

        Assert.That(text, Does.Contain("no result").And.Not.Contain("inside"));
    }

    [TestCase(0x24, 2, 0, 100, "2 count (limits 0 to 100 count): inside, 98 count below the highest")]
    [TestCase(0x24, 90, 10, 0xFFFF, "90 count (limits 10 to 65535 count): inside, 80 count above the lowest")]
    [TestCase(0x24, 5, 0, 0xFFFF, "5 count: the car gives no limit")]
    [TestCase(0x05, 20000, 0, 40000, "0.61 (limits 0 to 1.22): inside, 0.61 below the highest")]
    [TestCase(0x82, 5, 0, 10, "raw 5 (limits 0 to 10, unit 0x82 not known): inside")]
    public void TheEndOfTheScaleIsNotALimitAndUnitsAreNotGuessed(int unitId, int value, int min, int max, string expected)
    {
        string text = ObdSelfTestText.Describe(new("7E8", 1, 0x81, (byte)unitId, (ushort)value, (ushort)min, (ushort)max, "46"));

        Assert.That(text, Is.EqualTo(expected));
    }

    [Test]
    public void ADamagedReplyDoesNotMakeTheOlderValueLookNew()
    {
        DiagnosticSensorCatalogRow row = Row(Investigate(new("7E8", 1, "41057B", 0x05), new("7E8", 1, "41057B00", 0x05)), 0x05);

        Assert.Multiple(() =>
        {
            Assert.That(row.ValueDisplay, Is.EqualTo("83"));
            Assert.That(row.ValidityDisplay, Is.EqualTo("Valid"));
            Assert.That(row.RawHex, Is.EqualTo("41057B"));
            Assert.That(row.AvailabilityDisplay, Does.Contain("newest reply was damaged"));
        });
    }

    [Test]
    public void AnAnswerForAnItemTheCarSaysItLacksIsShownAsAContradiction()
    {
        DiagnosticInvestigationReport report = Investigate(new("7E8", 1, "410000100000", 0x00), new("7E8", 1, "411C06", 0x1C));

        Assert.That(Row(report, 0x1C).AvailabilityDisplay, Does.Contain("not supported, but it answered"));
    }

    [Test]
    public void ItemsShownInWordsUseTheSameWordsEverywhere()
    {
        DiagnosticInvestigationReport report = Investigate(new("7E8", 1, "411C06", 0x1C), new("7E8", 1, "410100076504", 0x01));
        DiagnosticSensorCatalogRow standard = Row(report, 0x1C);
        DiagnosticSensorCatalogRow readiness = Row(report, 0x01);

        Assert.Multiple(() =>
        {
            Assert.That(standard.DisplayName, Is.EqualTo("OBD Standard (PID 1C)"));
            Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, standard).Single().ValueDisplay, Is.EqualTo("EOBD"));
            Assert.That(DiagnosticSensorCatalogBuilder.BuildHistory(report, readiness).Single().ValueDisplay, Is.EqualTo(readiness.ValueDisplay));
            Assert.That(report.MissingInformation.Where(static m => m.Contains("0x1C", StringComparison.Ordinal)), Is.Empty);
        });
    }

    [TestCase("414F00000064", true)]
    [TestCase("415064000000", true)]
    [TestCase("414F00000000", false)]
    public void TheCarsOwnLargestValuesAreAWarning(string reply, bool warned)
    {
        DiagnosticInvestigationReport report = Investigate(new DiagnosticResponseEnvelope("7E8", 1, reply, Convert.FromHexString(reply)[1]));

        Assert.That(report.MissingInformation.Any(static m => m.Contains("own largest values", StringComparison.Ordinal)), Is.EqualTo(warned));
    }
}
