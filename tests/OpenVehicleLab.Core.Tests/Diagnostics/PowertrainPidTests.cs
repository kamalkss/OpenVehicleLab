using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class PowertrainPidTests
{
    private static DiagnosticInvestigationReport Read(string hex, byte pid, byte service = 0x01) =>
        OfflineDiagnosticInvestigator.Investigate(
            new VehicleApplicabilityProfile("car", "1.0"), null,
            [new DiagnosticResponseEnvelope("7E8", service, hex, ExpectedParameterId: pid, ExpectedFrame: service == 0x02 ? (byte)0 : null)]);

    private static string Listed(DiagnosticInvestigationReport report) => string.Join("; ", report.DecodedMeasurements.Select(static m =>
        $"{m.SignalId} {(m.Value is { } v ? Number(v) : "none")} {m.Unit}"));

    private static string Number(FixedPointValue value)
    {
        decimal number = value.Mantissa;
        for (int i = 0; i < -value.ScaleExponent; i++)
        {
            number /= 10m;
        }

        return number.ToString("F" + Math.Max(0, -value.ScaleExponent), System.Globalization.CultureInfo.InvariantCulture);
    }

    [TestCase("412CFF", 0x2C, "obd.commanded_egr 100.00 %")]
    [TestCase("412D00", 0x2D, "obd.egr_error -100.00000 %")]
    [TestCase("41590102", 0x59, "obd.fuel_rail_absolute_pressure 2580 kPa")]
    [TestCase("418E7D", 0x8E, "obd.engine_friction_percent_torque 0 %")]
    [TestCase("419D006400C8", 0x9D, "obd.engine_fuel_rate_multi 2.00 g/s")]
    [TestCase("419E0064", 0x9E, "obd.engine_exhaust_flow_rate 20.0 kg/h")]
    [TestCase("41660300400080", 0x66, "obd.maf_sensor_a 2.00000 g/s; obd.maf_sensor_b 4.00000 g/s")]
    [TestCase("41660200400080", 0x66, "obd.maf_sensor_b 4.00000 g/s")]
    [TestCase("41660000400080", 0x66, "obd.maf_sensor_a none g/s")]
    [TestCase("41780F1388000001900FA0", 0x78,
        "obd.egt_bank1_sensor1 460.0 degC; obd.egt_bank1_sensor2 -40.0 degC; obd.egt_bank1_sensor3 0.0 degC; obd.egt_bank1_sensor4 360.0 degC")]
    [TestCase("41780A1388019001901388", 0x78, "obd.egt_bank1_sensor2 0.0 degC; obd.egt_bank1_sensor4 460.0 degC")]
    [TestCase("4179010190000000000000", 0x79, "obd.egt_bank2_sensor1 0.0 degC")]
    [TestCase("417C0C0000000001901388", 0x7C, "obd.dpf_temp_bank2_inlet 0.0 degC; obd.dpf_temp_bank2_outlet 460.0 degC")]
    [TestCase("41780000000000000000 00", 0x78, "")]
    public void ValuesAreScaledAndAbsentSensorsAreLeftOut(string hex, int pid, string expected)
    {
        DiagnosticInvestigationReport report = Read(hex.Replace(" ", "", StringComparison.Ordinal), (byte)pid);

        Assert.That(Listed(report), Is.EqualTo(expected));
        Assert.That(report.MalformedResponses, Is.Empty);
    }

    [Test]
    public void AFreezeFrameCarriesEverySensorToo() =>
        Assert.That(Listed(Read("427800 03 01900320000000 00".Replace(" ", "", StringComparison.Ordinal), 0x78, 0x02)),
            Is.EqualTo("obd.egt_bank1_sensor1 0.0 degC; obd.egt_bank1_sensor2 40.0 degC"));

    [TestCase("41780301", 0x78)]
    [TestCase("4166030040", 0x66)]
    public void ATruncatedReplyIsMalformedAndGivesNoNumber(string hex, int pid)
    {
        DiagnosticInvestigationReport report = Read(hex, (byte)pid);

        Assert.That(report.DecodedMeasurements.Single().Validity, Is.EqualTo(SampleValidity.Invalid));
        Assert.That(report.DecodedMeasurements.Single().Value, Is.Null);
    }

    [Test]
    public void TheDpfPressureItemsStayUndecodedBecauseTheirLayoutIsNotKnown() =>
        Assert.That(ObdPidCatalog.All.Select(static d => d.ParameterId), Has.No.Member((byte)0x7A).And.No.Member((byte)0x7B));

    [Test]
    public void TheNewItemsHaveOneFixedLengthForGroupedQuestions()
    {
        (byte, int)[] expected = [(0x2C, 1), (0x2D, 1), (0x59, 2), (0x66, 5), (0x78, 9), (0x79, 9), (0x7C, 9), (0x8E, 1), (0x9D, 4), (0x9E, 2)];
        foreach ((byte pid, int length) in expected)
        {
            Assert.That(ObdMultiPid.TryGetDataLength(pid, out int found), Is.True, $"{pid:X2}");
            Assert.That(found, Is.EqualTo(length), $"{pid:X2}");
        }

        Assert.That(ObdPidCatalog.DefinitionVersion, Is.EqualTo("2.5"));
    }
}
