using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-50: self-test results with units and margins, and two more module identity items. Synthetic vectors.</summary>
[TestFixture]
public sealed class ObdSelfTestAndModuleInfoTests
{
    private static readonly string[] Checksums = ["17915CEF", "0000ABCD"];

    [TestCase(0x0A, 1000, 0, 2000, "122 mV (limits 0 to 244 mV): inside, 122 mV below the highest")]
    [TestCase(0x0A, 2000, 0, 2000, "244 mV (limits 0 to 244 mV): inside, 0 mV below the highest; close to the limit: 0 % of it left")]
    [TestCase(0x0B, 450, 0, 900, "0.45 V (limits 0 to 0.9 V): inside, 0.45 V below the highest")]
    [TestCase(0x8D, 0xFF00, 0x8000, 0x0000, "-1 mA (limits -128 to 0 mA): inside, 1 mA below the highest")]
    [TestCase(0x39, 40000, 0, 0xFFFF, "72.32 %: the car gives no limit")]
    [TestCase(0x24, 7, 10, 20, "7 count (limits 10 to 20 count): OUTSIDE, below the lowest by 3 count")]
    [TestCase(0x16, 400, 0, 1000, "0 degC (limits -40 to 60 degC): inside, 60 degC below the highest")]
    [TestCase(0x90, 0xFFFF, 0xFFF6, 10, "-1 ms (limits -10 to 10 ms): inside, 9 ms from the nearest limit")]
    [TestCase(0x10, 25, 0, 20, "25 ms (limits 0 to 20 ms): OUTSIDE, above the highest by 5 ms")]
    public void KnownUnitsAreScaledAndJudged(int unit, int value, int min, int max, string expected)
    {
        Assert.That(ObdSelfTestText.Describe(Result(unit, value, min, max)), Is.EqualTo(expected));
    }

    [TestCase(150, 100, 200, "raw 150 (limits 100 to 200, unit 0x42 not known): inside")]
    [TestCase(250, 100, 200, "raw 250 (limits 100 to 200, unit 0x42 not known): OUTSIDE")]
    // Read as signed numbers these limits give a different answer, so no answer is given.
    [TestCase(10, 0xFFF0, 20, "raw 10 (limits 65520 to 20, unit 0x42 not known): cannot tell if inside the limits")]
    public void AnUnknownUnitGetsNoUnitAndAVerdictOnlyWhenItIsCertain(int value, int min, int max, string expected)
    {
        Assert.That(ObdSelfTestText.Describe(Result(0x42, value, min, max)), Is.EqualTo(expected));
    }

    [TestCase(0x05, 6970, 6910, 0xFFFF, true)]
    [TestCase(0x05, 7600, 6910, 0xFFFF, false)]
    [TestCase(0x0B, 960, 0, 1000, true)]
    [TestCase(0x0B, 940, 0, 1000, false)]
    // Not run, unit not known, outside, a temperature, and a limit of zero: never called close.
    [TestCase(0x0B, 0, 0, 0, false)]
    [TestCase(0x42, 199, 100, 200, false)]
    [TestCase(0x0B, 1001, 0, 1000, false)]
    [TestCase(0x16, 999, 0, 1000, false)]
    [TestCase(0x8D, 0, 0x8000, 0, false)]
    public void AResultWithLessThanFivePercentLeftIsMarked(int unit, int value, int min, int max, bool close)
    {
        Assert.That(ObdSelfTestText.Describe(Result(unit, value, min, max)).Contains("close to the limit", StringComparison.Ordinal), Is.EqualTo(close));
    }

    [TestCase(0x01, 0x05, "Oxygen sensor monitor bank 1 sensor 1: rich-to-lean switch time")]
    [TestCase(0x06, 0x0A, "Oxygen sensor monitor bank 2 sensor 2: sensor period")]
    [TestCase(0x21, 0xA9, "Catalyst monitor bank 1: test A9 (manufacturer test)")]
    [TestCase(0x31, 0x8E, "EGR monitor bank 1: test 8E (manufacturer test)")]
    [TestCase(0x35, 0x80, "VVT monitor bank 1: test 80 (manufacturer test)")]
    [TestCase(0x3D, 0x81, "EVAP purge flow monitor: test 81 (manufacturer test)")]
    [TestCase(0x46, 0x07, "Oxygen sensor heater monitor bank 2 sensor 2: minimum sensor voltage")]
    [TestCase(0x81, 0x20, "Fuel system monitor bank 1: test 20")]
    [TestCase(0xE1, 0x01, "Self-test E1: rich-to-lean threshold voltage")]
    public void TestsAreNamedFromTheStandardNumbers(int monitor, int test, string expected) =>
        Assert.That(ObdSelfTestText.Name(Result(0x0B, 1, 0, 2) with { MonitorId = (byte)monitor, TestId = (byte)test }), Is.EqualTo(expected));

    [Test]
    public void TheValueListShowsEachTestOfEachModule()
    {
        DiagnosticSensorCatalogRow[] rows = Rows(
            new DiagnosticResponseEnvelope("7E8", 0x06, "460181" + "0A" + "03E8" + "0000" + "07D0", 0x01),
            new DiagnosticResponseEnvelope("7E9", 0x06, "460181" + "24" + "0007" + "000A" + "0014", 0x01));

        Assert.Multiple(() =>
        {
            Assert.That(rows.Where(r => r.ServiceId == 0x06), Has.Exactly(2).Items);
            Assert.That(rows.Single(r => r.SourceEcu == "7E9" && r.ServiceId == 0x06).ValueDisplay, Does.Contain("OUTSIDE"));
        });
    }

    [Test]
    public void ChecksumsAndModuleNameAreShown()
    {
        string name = Convert.ToHexString("ECM\0-EngineControl\0\0"u8.ToArray());
        DiagnosticSensorCatalogRow[] rows = Rows(
            new DiagnosticResponseEnvelope("7E8", 0x09, "490602" + "17915CEF" + "0000ABCD", 0x06),
            new DiagnosticResponseEnvelope("7E8", 0x09, "490A01" + name, 0x0A));

        Assert.Multiple(() =>
        {
            Assert.That(rows.Where(r => r.ParameterId == 0x06).Select(r => r.ValueDisplay), Is.EquivalentTo(Checksums));
            Assert.That(rows.Single(r => r.ParameterId == 0x0A).ValueDisplay, Is.EqualTo("ECM-EngineControl"));
        });
    }

    [TestCase("490602" + "17915CEF", 0x06)]
    [TestCase("490A01" + "45434D", 0x0A)]
    public void ACutReplyShowsNothing(string hex, int part)
    {
        Assert.That(Rows(new DiagnosticResponseEnvelope("7E8", 0x09, hex, (byte)part)), Is.Empty);
    }

    private static DiagnosticSensorCatalogRow[] Rows(params DiagnosticResponseEnvelope[] responses) =>
        [.. DiagnosticSensorCatalogBuilder.Build(OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses))
            .Where(static r => r.ServiceId is 0x06 or 0x09 && r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded)];

    private static ObdMonitorTestResult Result(int unit, int value, int min, int max) =>
        new("7E8", 0x01, 0x81, (byte)unit, (ushort)value, (ushort)min, (ushort)max, "46");
}
