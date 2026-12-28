using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.ObdOnUds;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics.ObdOnUds;

/// <summary>Offline decoding of OBDonUDS replies. All bytes are invented.</summary>
[TestFixture]
public sealed class ObdOnUdsTests
{
    private const string Ecu = "7E8";

    private static DiagnosticInvestigationReport Investigate(params DiagnosticResponseEnvelope[] replies) =>
        OfflineDiagnosticInvestigator.Investigate(null, null, replies);

    private static DiagnosticResponseEnvelope Did(string hex, ushort? asked = null) => new(Ecu, 0x22, hex, ExpectedIdentifier16: asked);

    [TestCase("62F4057B", "41057B")]
    [TestCase("62F40C1AF8", "410C1AF8")]
    [TestCase("62F45B80", "415B80")]
    [TestCase("62F4A600012345", "41A600012345")]
    [TestCase("62F467037D7E", "4167037D7E")]
    public void AnObdIdentifierReadsAsItsPidAndKeepsItsOwnBytes(string viaUds, string viaPid)
    {
        var uds = Investigate(Did(viaUds)).DecodedMeasurements;
        var pid = Investigate(new DiagnosticResponseEnvelope(Ecu, 0x01, viaPid)).DecodedMeasurements;

        Assert.That(uds.Select(m => (m.SignalId, m.SourceEcu, m.Value, m.Unit, m.Validity)),
            Is.EqualTo(pid.Select(m => (m.SignalId, m.SourceEcu, m.Value, m.Unit, m.Validity))));
        Assert.That(uds, Is.Not.Empty);
        Assert.That(uds.Select(m => m.RawResponseHex), Is.All.EqualTo(viaUds));
        Assert.That(uds.Select(m => m.EvidenceReference!.RawHex), Is.All.EqualTo(viaUds));
    }

    [Test]
    public void ReadingsByIdentifierReachTheRulesAndDerivedValuesAsPidReadingsDo()
    {
        string[] data = ["057B", "0C1AF8", "0680", "0790", "0B21", "0F50", "100226", "3365", "4239D0", "4603", "4F00000000"];
        var uds = Investigate([.. data.Select(d => Did("62F4" + d))]);
        var pid = Investigate([.. data.Select(d => new DiagnosticResponseEnvelope(Ecu, 0x01, "41" + d))]);

        Assert.That(uds.DerivedSignals!.Samples.Select(s => (s.SignalId, s.Value)),
            Is.EqualTo(pid.DerivedSignals!.Samples.Select(s => (s.SignalId, s.Value))));
        Assert.That(uds.ProductionRules!.Findings.Select(f => f.ToString()).Count(), Is.EqualTo(pid.ProductionRules!.Findings.Length));
        Assert.That(uds.ProductionRules.NotAssessed.Length, Is.EqualTo(pid.ProductionRules.NotAssessed.Length));
    }

    [Test]
    public void ABitmapByIdentifierSaysWhichPidsExist()
    {
        var report = Investigate(Did("62F40008000000"));

        Assert.That(report.CapabilitySummaries.Single().SupportedParameters, Does.Contain((byte)0x05));
        Assert.That(report.MalformedResponses, Is.Empty);
    }

    [TestCase("7F2231", (ushort)0xF405, DiagnosticQueryOutcome.NegativeResponse)]
    [TestCase("62F40C1AF8", (ushort)0xF405, DiagnosticQueryOutcome.UnrelatedResponse)]
    [TestCase("62F405", null, DiagnosticQueryOutcome.MalformedResponse)]
    public void ARefusedWrongOrShortReplyGivesNoValue(string hex, ushort? asked, DiagnosticQueryOutcome expected)
    {
        DecodedDiagnosticMeasurement reading = Investigate(Did(hex, asked)).DecodedMeasurements.Single();

        Assert.That((reading.QueryOutcome, reading.Value), Is.EqualTo((expected, (FixedPointValue?)null)));
    }

    // The bytes spell an invented vehicle number. Nothing of the reply may be kept.
    [TestCase("62F19031484743", null)]
    [TestCase("62F80231484743", null)]
    [TestCase("7F2231", (ushort)0xF190)]
    public void AVehicleNumberReplyIsDroppedWhole(string hex, ushort? asked)
    {
        var report = Investigate(Did(hex, asked));

        Assert.That(report.DecodedMeasurements, Is.Empty);
        Assert.That(report.ObservedRawResponses, Is.Empty);
        Assert.That(report.MissingInformation, Has.Some.Contains("vehicle number"));
        Assert.That(string.Join(' ', report.MissingInformation), Does.Not.Contain("31484743"));
    }

    [TestCase("5942 33 FF FF 04 20 010013 08", "P0100-13", DtcStatusCategory.Stored, (byte)0x20)]
    [TestCase("5942 33 FF FF 04 40 030100 04", "P0301", DtcStatusCategory.Pending, (byte)0x40)]
    [TestCase("5955 33 FF 04 042000 08", "P0420", DtcStatusCategory.Permanent, null)]
    public void WwhObdFaultCodesDecode(string spaced, string code, DtcStatusCategory status, byte? severity)
    {
        var report = Investigate(new DiagnosticResponseEnvelope(Ecu, 0x19, spaced.Replace(" ", "", StringComparison.Ordinal)));

        ParsedDiagnosticTroubleCode dtc = report.ReportedDtcs.Single();
        Assert.That((dtc.DisplayCode, dtc.StatusCategory, dtc.SeverityByte, dtc.ReportingEcu), Is.EqualTo((code, status, severity, Ecu)));
    }

    [TestCase("594233FFFF04200100")]
    [TestCase("595533FF02042000 08")]
    public void ATruncatedOrOtherFormatWwhListGivesNoCodes(string hex)
    {
        var report = Investigate(new DiagnosticResponseEnvelope(Ecu, 0x19, hex.Replace(" ", "", StringComparison.Ordinal)));

        Assert.That(report.ReportedDtcs, Is.Empty);
        Assert.That(report.MalformedResponses.Length + report.MissingInformation.Count(m => m.Contains("0x19", StringComparison.Ordinal)), Is.GreaterThan(0));
    }

    [Test]
    public void AZevIdentifierIsNotGuessedAt()
    {
        Assert.That(ZevOnUdsCatalog.DescribeUndecoded(0xF5A1), Does.StartWith("Unknown").And.Contain("0xF5A1"));
    }
}
