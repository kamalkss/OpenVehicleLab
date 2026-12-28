using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// CAR-52: maker-specific reads (21 and 22) in the one definition format, each with a source, a licence and a level.
/// Everything here is invented; no real Toyota identifier meaning is claimed.
/// </summary>
[TestFixture]
public sealed class ToyotaReadDefinitionTests
{
    private static string Pack(string service = "33", string id = "1", int? level = 2, string license = "\"licenseNotice\": \"invented\",") => $$"""
        {
          "formatVersion": "ovl.vehicle-def.v1", "definitionId": "synthetic.local", "definitionVersion": "1",
          "manufacturer": "Synthetic", "model": "Car", "verificationStatus": "Candidate", {{license}}
          "signals": [{
            "signalId": "synthetic.temp", "displayName": "Invented temperature", "vehicleSystem": "Test",
            "serviceId": {{service}}, "dataIdentifier": {{id}}, "expectedMinPayloadBytes": 1, "byteOffset": 0, "byteLength": 1,
            "isSigned": false, "byteOrder": "BigEndian", "scale": 1, "offset": -40, "unit": "degC",
            "sourceReference": "invented for this test"{{(level is null ? "" : $", \"level\": {level}")}}
          }]
        }
        """;

    [TestCase(1, "unconfirmed")]
    [TestCase(2, "unconfirmed")]
    [TestCase(3, null)]
    public void ALocalIdentifierReplyDecodesAndSaysWhetherItIsConfirmed(int level, string? note)
    {
        DecodedDiagnosticMeasurement m = Decode(Pack(level: level));

        Assert.That(m.Value!.Value.Mantissa, Is.EqualTo(60));
        Assert.That((m.ServiceId, m.Unit), Is.EqualTo(((byte)0x21, "degC")));
        if (note is null)
        {
            Assert.That(m.FailureReason ?? "", Does.Not.Contain("unconfirmed"));
        }
        else
        {
            Assert.That(m.FailureReason, Does.Contain(note));
        }
    }

    [Test]
    public void LevelZeroShowsNoValue()
    {
        DecodedDiagnosticMeasurement m = Decode(Pack(level: 0));

        Assert.That(m.Value, Is.Null);
        Assert.That(m.FailureReason, Does.Contain("level 0"));
    }

    [TestCase("33", "1", null, "level")]
    [TestCase("33", "1", 4, "level")]
    [TestCase("34", "1", null, "level")]
    [TestCase("33", "256", 2, "one byte")]
    [TestCase("46", "1", 2, "serviceId")]
    public void AnIncompleteOrWiderReadIsRejected(string service, string id, int? level, string expected)
    {
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(Pack(service, id, level));

        Assert.That(result.IsValid, Is.False);
        Assert.That(string.Join(" ", result.Errors), Does.Contain(expected));
    }

    [Test]
    public void ALocalIdentifierPackWithoutALicenceIsRejected()
    {
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(Pack(license: ""));

        Assert.That(result.IsValid, Is.False);
        Assert.That(string.Join(" ", result.Errors), Does.Contain("licenseNotice"));
    }

    [Test]
    public void ADataByIdentifierPackWithoutALicenceIsRejectedToo()
    {
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(Pack(service: "34", license: ""));

        Assert.That(string.Join(" ", result.Errors), Does.Contain("licenseNotice"));
    }

    private static DecodedDiagnosticMeasurement Decode(string json)
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            new VehicleApplicabilityProfile("synthetic", "1", "Synthetic", "Car"),
            manualDtcs: null,
            responses: [new DiagnosticResponseEnvelope("7E8", 0x21, "610164", ExpectedIdentifier16: 1)],
            vehicleDefinition: VehicleDefinitionLoader.LoadFromJson(json).Pack);
        return report.DecodedMeasurements.Single();
    }
}
