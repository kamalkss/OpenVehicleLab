using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class NewPidAndFingerprintTests
{
    private static DiagnosticInvestigationReport Report(string? manufacturer, params (string Ecu, byte Service, string Hex)[] replies) =>
        OfflineDiagnosticInvestigator.Investigate(
            manufacturer is null ? null : new VehicleApplicabilityProfile("a-car", "1.0", manufacturer: manufacturer),
            null,
            replies.Select(static r => new DiagnosticResponseEnvelope(r.Ecu, r.Service, r.Hex)));

    private static string Values(DiagnosticInvestigationReport report) => string.Join("; ", report.DecodedMeasurements
        .Where(static m => m.Value is not null)
        .Select(static m => $"{m.SignalId}={m.Value!.Value.Mantissa}e{m.Value.Value.ScaleExponent}"));

    [TestCase("415BFF", "obd.hybrid_battery_remaining_life=10000e-2")]
    [TestCase("41A6FFFFFFFF", "obd.odometer=4294967295e-1")]
    [TestCase("4167035A64", "obd.coolant_temp_sensor1=50e0; obd.coolant_temp_sensor2=60e0")]
    [TestCase("4167015A00", "obd.coolant_temp_sensor1=50e0")]
    [TestCase("4167020064", "obd.coolant_temp_sensor2=60e0")]
    public void TheNewValuesDecode(string reply, string expected) =>
        Assert.That(Values(Report(null, ("7E8", 0x01, reply))), Is.EqualTo(expected));

    [Test]
    public void BothCoolantSensorsAreListed()
    {
        string listed = string.Join("; ", DiagnosticSensorCatalogBuilder.Build(Report(null, ("7E8", 0x01, "4167035A64")))
            .Where(static r => r.SignalId.StartsWith("obd.coolant_temp_sensor", StringComparison.Ordinal))
            .Select(static r => $"{r.SignalId}={r.ValueDisplay}").Order(StringComparer.Ordinal));

        Assert.That(listed, Is.EqualTo("obd.coolant_temp_sensor1=50; obd.coolant_temp_sensor2=60"));
    }

    private static string Ascii(string text, int width) => Convert.ToHexString(
        [.. System.Text.Encoding.ASCII.GetBytes(text), .. new byte[width - text.Length]]);

    [Test]
    public void AFingerprintIsMadeFromWhatModulesSayAboutTheirSoftware()
    {
        VehicleFingerprint found = VehicleFingerprinter.Build(Report(
            "Toyota",
            ("7E8", 0x09, "490401" + Ascii("89663-12345", 16)),
            ("7E8", 0x09, "490601A1B2C3D4"),
            ("7E8", 0x09, "490A01" + Ascii("ECM-Engine", 20)),
            ("7E8", 0x01, "411C06"),
            ("7E8", 0x01, "410098180001")));

        Assert.Multiple(() =>
        {
            Assert.That(found.CanIdWidth, Is.EqualTo("11-bit"));
            Assert.That(string.Join(",", found.RespondingEcus), Is.EqualTo("7E8"));
            Assert.That(string.Join(",", found.CalibrationIds), Is.EqualTo("89663-12345"));
            Assert.That(string.Join(",", found.VerificationNumbers), Is.EqualTo("A1B2C3D4"));
            Assert.That(string.Join(",", found.EcuNames), Is.EqualTo("ECM-Engine"));
            Assert.That(found.ObdStandard, Is.EqualTo("06"));
            Assert.That(found.SupportedPidSummary, Does.StartWith("7E8: 01 04 05"));
            Assert.That(found.EcuSupplierFamily, Is.EqualTo("Denso"));
            Assert.That(found.Warnings, Is.Empty);
        });
    }

    [TestCase("18DAF110", "37805-RSA-G01", "Keihin", "29-bit")]
    [TestCase("7E8", "1037123456", "Bosch", "11-bit")]
    public void ACarThatIsNotTheChosenOneIsWarnedAbout(string ecu, string calibration, string family, string width)
    {
        DiagnosticInvestigationReport report = Report("Toyota", (ecu, 0x09, "490401" + Ascii(calibration, 16)));

        VehicleFingerprint found = VehicleFingerprinter.Build(report);

        Assert.That(found.EcuSupplierFamily, Is.EqualTo(family));
        Assert.That(found.CanIdWidth, Is.EqualTo(width));
        Assert.That(found.Warnings, Is.Not.Empty);
        Assert.That(report.ExplicitLimitations, Is.SupersetOf(found.Warnings));
    }

    [Test]
    public void AVehicleNumberIsNeverKept()
    {
        // Seventeen characters in the form of a vehicle number, in a field that should hold a module name.
        VehicleFingerprint found = VehicleFingerprinter.Build(Report(null, ("7E8", 0x09, "490A01" + Ascii("JTHAA00A000000000", 20))));

        Assert.That(found.EcuNames, Is.Empty);
        Assert.That(found.EcuSupplierFamily, Is.EqualTo("Unknown"));
        Assert.That(found.CanIdWidth, Is.EqualTo("11-bit"));
    }
}
