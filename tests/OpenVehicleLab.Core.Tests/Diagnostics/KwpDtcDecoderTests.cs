using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Fault codes read with the older KWP2000 request 18, answered with 58.</summary>
[TestFixture]
public sealed class KwpDtcDecoderTests
{
    [TestCase("580152012F", "C1201")]
    [TestCase("5802030120000000", "P0301")]
    [TestCase("5800", "")]
    public void AWholeReplyGivesItsCodes(string reply, string codes)
    {
        ObdDtcParseResult result = KwpDtcDecoder.Parse(Convert.FromHexString(reply), "7B8");

        Assert.That(result.IsMalformed, Is.False, result.ErrorDetail);
        Assert.That(string.Join(' ', result.Codes.Select(static c => c.DisplayCode)), Is.EqualTo(codes));
        Assert.That(result.Codes.Select(static c => (c.ReportingEcu, c.CodeFormat)), Has.All.EqualTo(("7B8", "KWP-2Byte-ISO14230")));
    }

    [TestCase("58")]
    [TestCase("5801520120FF")]
    [TestCase("58025201 2F")]
    [TestCase("580152 01")]
    [TestCase("590152012F")]
    public void ACutOrOverlongReplyIsMalformed(string reply)
    {
        ObdDtcParseResult result = KwpDtcDecoder.Parse(Convert.FromHexString(reply.Replace(" ", string.Empty, StringComparison.Ordinal)), "7B8");

        Assert.That((result.IsMalformed, result.Codes.Length), Is.EqualTo((true, 0)));
    }

    [TestCase("7F1878", DiagnosticQueryOutcome.ResponsePending)]
    [TestCase("7F1811", DiagnosticQueryOutcome.UnsupportedOperation)]
    [TestCase("7F1833", DiagnosticQueryOutcome.NegativeResponse)]
    public void ARefusalIsNotAFaultList(string reply, DiagnosticQueryOutcome outcome)
    {
        ObdDtcParseResult result = KwpDtcDecoder.Parse(Convert.FromHexString(reply), "7B8");

        Assert.That((result.QueryOutcome, result.Codes.Length), Is.EqualTo((outcome, 0)));
    }

    [TestCase("1800FF00", true)]
    [TestCase("1802FF00", true)]
    [TestCase("1801FF00", false)]
    [TestCase("1800FFFF", false)]
    [TestCase("1800FF", false)]
    [TestCase("1800FF0000", false)]
    [TestCase("14FF00", false)]
    [TestCase("14FFFFFF", false)]
    public void OnlyTheTwoExactReadsByStatusPassTheGuard(string request, bool allowed) =>
        Assert.That(EnhancedReadGuard.ServiceRefusal(Convert.FromHexString(request)) is null, Is.EqualTo(allowed));

    [TestCase("Toyota / Lexus (chosen by you)", 1)]
    [TestCase("Honda / Acura (chosen by you)", 0)]
    public void C1201IsLinkedToTheEngineForAChosenToyotaGroupToo(string maker, int links)
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            new("generic-obd2", "1.0", manufacturer: maker), null,
            [new DiagnosticResponseEnvelope("7E8", 0x03, "43010171"), new DiagnosticResponseEnvelope("7B8", 0x18, "580152012F")]);

        Assert.That(SystemHealthMatrixBuilder.Build(report).Links, Has.Length.EqualTo(links));
    }

    [Test]
    public void ARecordedReplyReachesTheCheckUpAsAListByStatus()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, [new DiagnosticResponseEnvelope("7B8", 0x18, "580152012F")]);

        SystemHealthRow module = SystemHealthMatrixBuilder.Build(report).Rows.Single();

        Assert.That(report.ReportedDtcs.Single().DisplayCode, Is.EqualTo("C1201"));
        Assert.That((module.Status, module.Codes.Single()), Is.EqualTo((SystemHealthStatus.FaultsPresent, "C1201")));
    }
}
