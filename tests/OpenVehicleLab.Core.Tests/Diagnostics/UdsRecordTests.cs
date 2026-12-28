using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Three-byte fault codes, and the saved values (0x19 0x04) and extra records (0x19 0x06) of one code.</summary>
[TestFixture]
public sealed class UdsRecordTests
{
    private static readonly VehicleApplicabilityProfile Car =
        new("synthetic-car", "1.0", manufacturer: "Synthetic", model: "Demo");

    /// <summary>Invented layouts. DID 1001 is two bytes, DID 1002 one byte; extended record 0x10 is four bytes.</summary>
    internal static VehicleDefinitionValidationResult Definition()
    {
        static string Signal(string id, string service, string identifier, int length, int offset, int bytes, string unit, string scale = "1") => $$"""
            {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":"{{service}}",
             "dataIdentifier":"{{identifier}}","expectedMinPayloadBytes":{{length}},"dataLength":{{length}},
             "byteOffset":{{offset}},"byteLength":{{bytes}},"isSigned":false,"byteOrder":"BigEndian","scale":{{scale}},
             "offset":0,"unit":"{{unit}}","sourceReference":"test","level":3}
            """;
        string json = $$"""
            {"formatVersion":"ovl.vehicle-def.v1","definitionId":"test-pack","definitionVersion":"1",
             "manufacturer":"Synthetic","model":"Demo","licenseNotice":"test","signals":[
             {{Signal("test.rpm", "22", "1001", 2, 0, 2, "rpm")}},
             {{Signal("test.temp", "22", "1002", 1, 0, 1, "degC")}},
             {{Signal("dtc.inf_code", "19", "10", 4, 0, 2, "count")}},
             {{Signal("dtc.occurrence_counter", "19", "10", 4, 2, 1, "count")}},
             {{Signal("dtc.aging_counter", "19", "10", 4, 3, 1, "count")}}]}
            """;
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(json, Car);
        Assert.That(result.IsValid, Is.True, string.Join("; ", result.Errors));
        return result;
    }

    private static ParsedDiagnosticTroubleCode Code(string threeBytes) =>
        UdsEnhancedDecoder.ParseReadDtcInformation(Convert.FromHexString("5902FF" + threeBytes + "09"), "7E8", 0x02).Codes[0];

    private static UdsDtcRecordResult Read(string hex, VehicleDefinitionValidationResult? definition = null) =>
        UdsDtcRecordDecoder.Parse(Convert.FromHexString(hex), "7E8", expectedSubFunction: null, definition);

    [TestCase("010013", "P0100-13", DtcNamespace.SaeJ2012Standard, "Circuit open")]
    [TestCase("1F6C71", "P1F6C-71", DtcNamespace.ManufacturerSpecific, "Actuator stuck")]
    [TestCase("C12387", "U0123-87", DtcNamespace.SaeJ2012Standard, "Missing message")]
    [TestCase("0100FE", "P0100-FE", DtcNamespace.SaeJ2012Standard, null)]
    public void AFailureTypeByteIsShownWithItsCode(string bytes, string shown, DtcNamespace space, string? meaning)
    {
        ParsedDiagnosticTroubleCode code = Code(bytes);

        Assert.Multiple(() =>
        {
            Assert.That(code.DisplayCode, Is.EqualTo(shown));
            Assert.That(code.BaseCode, Is.EqualTo(shown[..5]));
            Assert.That(code.Namespace, Is.EqualTo(space));
            Assert.That(code.FailureTypeDescription, Is.EqualTo(meaning));
            Assert.That(Convert.ToHexString(code.RawBytes.AsSpan()), Is.EqualTo(bytes));
        });
    }

    [Test]
    public void AFaultWithAFailureTypeStillFindsWhatIsKnownAboutItsCode()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            null, null, [new DiagnosticResponseEnvelope("7E8", 0x19, "5902FF01711309", ExpectedSubFunction: 0x02)]);

        Assert.That(report.ReportedDtcs[0].DisplayCode, Is.EqualTo("P0171-13"));
        Assert.That(report.DtcKnowledgeMatches.Select(static k => k.Code), Does.Contain("P0171"));
    }

    [Test]
    public void SnapshotRecordsAreSplitByTheLengthsTheDefinitionGives()
    {
        UdsDtcRecordResult result = Read("590401001309" + "0102" + "10010C80" + "10025A" + "0201" + "10021E", Definition());

        Assert.That(result.Outcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        Assert.That(string.Join(",", result.Records.Select(static r => r.RecordNumber)), Is.EqualTo("1,2"));
        UdsDtcRecord first = result.Records[0];
        Assert.Multiple(() =>
        {
            Assert.That(first.DisplayCode, Is.EqualTo("P0100-13"));
            Assert.That(first.Status, Is.EqualTo(0x09));
            Assert.That(string.Join(",", first.Values.Select(static v => v.RawHex)), Is.EqualTo("0C80,5A"));
            Assert.That(first.Values[0].Decoded[0].SignalId, Is.EqualTo("test.rpm"));
            Assert.That(first.Values[0].Decoded[0].Value!.Value.Mantissa, Is.EqualTo(3200));
            Assert.That(result.Records[1].Values[0].Decoded[0].Value!.Value.Mantissa, Is.EqualTo(30));
        });
    }

    [Test]
    public void WithoutADefinitionTheSnapshotIsKeptAsSentAndNotSplitByGuess()
    {
        UdsDtcRecordResult result = Read("590401001309" + "0102" + "10010C8010025A");

        Assert.That(result.Outcome, Is.EqualTo(DiagnosticQueryOutcome.PositiveResponse));
        UdsRecordValue value = result.Records.Single().Values.Single();
        Assert.That(value.Identifier, Is.EqualTo(0x1001));
        Assert.That(value.RawHex, Is.EqualTo("0C8010025A"));
        Assert.That(value.Decoded, Is.Empty);
        Assert.That(result.Records[0].Note, Does.Contain("not split"));
    }

    [Test]
    public void AnExtendedRecordGivesTheInfCodeAndCountersOnlyWhenADefinitionSaysWhereTheyAre()
    {
        const string Reply = "59060AA600" + "09" + "10007B0305";

        UdsDtcRecord known = Read(Reply, Definition()).Records.Single();
        UdsDtcRecord unknown = Read(Reply).Records.Single();

        Assert.Multiple(() =>
        {
            Assert.That(known.DisplayCode, Is.EqualTo("P0AA6"));
            Assert.That(known.InfCode, Is.EqualTo("123"));
            Assert.That(known.OccurrenceCounter, Is.EqualTo(3));
            Assert.That(known.AgingCounter, Is.EqualTo(5));
            Assert.That(unknown.RecordNumber, Is.EqualTo(0x10));
            Assert.That(unknown.Values.Single().RawHex, Is.EqualTo("007B0305"));
            Assert.That(unknown.InfCode, Is.Null);
            Assert.That(unknown.OccurrenceCounter, Is.Null);
        });
    }

    [TestCase("5904010013")]
    [TestCase("590401001309" + "01")]
    [TestCase("590401001309" + "0101" + "10")]
    [TestCase("590401001309" + "0101" + "1001")]
    [TestCase("590401001309" + "0101" + "10010C")]
    [TestCase("590401001309" + "0102" + "10010C80")]
    [TestCase("5906010013")]
    [TestCase("590601001309" + "10")]
    [TestCase("590601001309" + "10007B")]
    public void ACutOffReplyIsMalformedAndGivesNoRecord(string reply)
    {
        UdsDtcRecordResult result = Read(reply, Definition());

        Assert.That(result.Outcome, Is.EqualTo(DiagnosticQueryOutcome.MalformedResponse));
        Assert.That(result.Records, Is.Empty);
    }

    [TestCase("7F1911")]
    [TestCase("7F1912")]
    [TestCase("7F1931")]
    public void ARefusalSaysTheModuleDoesNotSupportTheQuestion(string reply) =>
        Assert.That(Read(reply).Outcome, Is.EqualTo(DiagnosticQueryOutcome.UnsupportedOperation));

    [Test]
    public void SavedValuesAreInTheReportAndNeverAmongTheLiveValues()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            Car,
            null,
            [new DiagnosticResponseEnvelope("7E8", 0x19, "590401001309010110010C80", ExpectedSubFunction: 0x04)],
            vehicleDefinition: Definition().Pack);

        Assert.That(report.DtcRecords.Single().Values.Single().Decoded.Single().SignalId, Is.EqualTo("test.rpm"));
        Assert.That(report.DecodedMeasurements, Is.Empty);
        Assert.That(report.MalformedResponses, Is.Empty);
    }
}
