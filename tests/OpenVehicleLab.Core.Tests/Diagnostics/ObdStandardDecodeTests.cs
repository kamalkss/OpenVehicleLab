using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// CAR-49: standard items that were saved raw. Every vector is synthetic, worked out from two public sources that
/// agree (Wikipedia "OBD-II PIDs" and OBDb/SAEJ1979; python-OBD was compared for 55-58). Nothing was copied.
/// </summary>
[TestFixture]
public sealed class ObdStandardDecodeTests
{
    [TestCase("41534E20", "100", "kPa")]
    [TestCase("41558000", "0", "%")]
    [TestCase("4156FF", "99.21875", "%")]
    [TestCase("415700", "-100", "%")]
    [TestCase("41588080", "0", "%")]
    [TestCase("415AFF", "100", "%")]
    [TestCase("415D6900", "0", "deg")]
    [TestCase("415D0000", "-210", "deg")]
    [TestCase("41617D", "0", "%")]
    [TestCase("416200", "-125", "%")]
    [TestCase("41630100", "256", "Nm")]
    public void NumericItemsDecode(string hex, string expected, string unit)
    {
        DecodedDiagnosticMeasurement m = ObdPidDecoder.DecodeResponse(Convert.FromHexString(hex), "7E8");

        Assert.Multiple(() =>
        {
            Assert.That(m.Validity, Is.EqualTo(SampleValidity.Valid));
            Assert.That(Number(m.Value!.Value), Is.EqualTo(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture)));
            Assert.That(m.Unit, Is.EqualTo(unit));
        });
    }

    [TestCase("41534E")]
    [TestCase("415D69")]
    [TestCase("4155808080")]
    [TestCase("416100FF")]
    public void WrongLengthGivesNoValue(string hex)
    {
        DecodedDiagnosticMeasurement m = ObdPidDecoder.DecodeResponse(Convert.FromHexString(hex), "7E8");

        Assert.That(m.Value, Is.Null);
    }

    [TestCase(0x41, "0007FF00", "Not finished: none")]
    [TestCase(0x41, "0007FFFF", "Finished: Misfire, Fuel system, Components. Not finished: Catalyst, Heated catalyst, Evaporative system, Secondary air, A/C refrigerant or particulate filter, Oxygen sensor, Oxygen sensor heater, EGR/VVT")]
    [TestCase(0x01, "82076500", "Warning lamp ON, 2 codes")]
    [TestCase(0x13, "33", "bank 1 sensor 1, bank 1 sensor 2, bank 2 sensor 1, bank 2 sensor 2")]
    [TestCase(0x1D, "0F", "bank 1 sensor 1, bank 1 sensor 2, bank 2 sensor 1, bank 2 sensor 2")]
    [TestCase(0x1C, "06", "EOBD")]
    [TestCase(0x12, "04", "off or from outside air")]
    [TestCase(0x1E, "01", "power take-off on")]
    [TestCase(0x51, "01", "petrol")]
    [TestCase(0x4F, "02080019", "lambda 2, oxygen sensor 8 V, oxygen sensor current car default, manifold pressure 250 kPa")]
    [TestCase(0x50, "1B000000", "air flow 270 g/s")]
    public void ListedItemsAreDescribed(int pid, string data, string expected)
    {
        Assert.That(ObdStatusText.TryDescribe((byte)pid, Convert.FromHexString(data), out string? text), Is.True);
        Assert.That(text, Does.Contain(expected));
    }

    [TestCase(0x1C, "FE")]
    [TestCase(0x12, "03")]
    [TestCase(0x51, "63")]
    [TestCase(0x13, "33FF")]
    [TestCase(0x41, "0007FF")]
    [TestCase(0x99, "01")]
    public void AnUnknownNumberOrWrongLengthStaysUndecoded(int pid, string data)
    {
        Assert.That(ObdStatusText.TryDescribe((byte)pid, Convert.FromHexString(data), out string? text), Is.False);
        Assert.That(text, Is.Null);
    }

    [Test]
    public void TheValueListShowsReadinessAndListedItemsAsText()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs: null,
            responses:
            [
                new DiagnosticResponseEnvelope("7E8", 0x01, "410100076504", 0x01),
                new DiagnosticResponseEnvelope("7E8", 0x01, "411C06", 0x1C),
                new DiagnosticResponseEnvelope("7E8", 0x01, "411CFE", 0x1C),
            ]);

        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(report)];

        Assert.Multiple(() =>
        {
            Assert.That(rows.Single(r => r.ParameterId == 0x01).ValueDisplay, Does.Contain("Not finished: Evaporative system"));
            // The newest reply is a number we do not know, so no older text is shown in its place.
            Assert.That(rows.Single(r => r.ParameterId == 0x1C).AvailabilityState, Is.Not.EqualTo(DiagnosticSensorAvailabilityState.SupportedDecoded));
        });
    }

    private static decimal Number(FixedPointValue v) => v.Mantissa * (decimal)Math.Pow(10, v.ScaleExponent);
}
