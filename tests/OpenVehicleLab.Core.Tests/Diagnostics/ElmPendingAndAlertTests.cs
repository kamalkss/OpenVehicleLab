using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-43: a module may answer "please wait" (7F xx 78) before the real reply, and an adapter may restart.</summary>
[TestFixture]
public sealed class ElmPendingAndAlertTests
{
    private static readonly string[] OneModule = ["7E8"];
    private static readonly string[] TwoModules = ["7E8", "7E9"];

    [Test]
    public void PleaseWaitThenTheReplyIsTheReply()
    {
        ElmResponseParseResult r = Parse("010C", "7E8 03 7F 01 78\r7E8 04 41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(Payload(r, 0), Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
    }

    [Test]
    public void PleaseWaitFromOneOfTwoModulesDoesNotHideTheOther()
    {
        ElmResponseParseResult r = Parse("010C", "7E8 03 7F 01 78\r7E9 04 41 0C 00 00\r7E8 04 41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders.Select(x => x.SourceEcu), Is.EquivalentTo(TwoModules));
    }

    [Test]
    public void PleaseWaitThenALongReplyStillAssembles()
    {
        ElmResponseParseResult r = Parse("03", "7E8 03 7F 03 78\r7E8 10 0A 43 04 01 33 01 34\r7E8 21 02 00 02 01 55 55 55\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders[0].IsIsoTpReassembled, Is.True);
        Assert.That(r.Responders[0].ApplicationPayload, Has.Length.EqualTo(10));
    }

    [Test]
    public void PleaseWaitAloneIsNeverAValueOrAnEmptyFaultList()
    {
        ElmResponseParseResult r = Parse("03", "7E8 03 7F 03 78\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Timeout));
        Assert.That(r.Responders, Is.Empty);
    }

    [Test]
    public void AModuleThatOnlySaidPleaseWaitMakesTheExchangeIncomplete()
    {
        ElmResponseParseResult r = Parse("03", "7E8 02 43 00\r7E9 03 7F 03 78\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.PartialWithAdapterError));
        Assert.That(r.Responders.Select(x => x.SourceEcu), Is.EqualTo(OneModule));
        Assert.That(r.ErrorDetail, Does.Contain("7E9"));
    }

    [Test]
    public void EndlessPleaseWaitIsRefused()
    {
        string waits = string.Concat(Enumerable.Repeat("7E8 03 7F 01 78\r", 9));
        ElmResponseParseResult r = Parse("010C", waits + "7E8 04 41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Malformed));
        Assert.That(r.Responders, Is.Empty);
    }

    [Test]
    public void AnotherRefusalStillRefuses()
    {
        ElmResponseParseResult r = Parse("010C", "7E8 03 7F 01 12\r");

        Assert.That(Payload(r, 0), Is.EqualTo(new byte[] { 0x7F, 0x01, 0x12 }));
    }

    [Test]
    public void PleaseWaitForAnotherServiceIsNotIgnored()
    {
        ElmResponseParseResult r = Parse("010C", "7E8 03 7F 09 78\r7E8 04 41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Malformed));
    }

    [TestCase("LV RESET\r")]
    [TestCase("ACT ALERT\r")]
    [TestCase("LP ALERT\r")]
    [TestCase("!LP ALERT\r")]
    [TestCase("ELM327 v1.5\r")]
    [TestCase("7E8 04 41 0C 1A F8\rLV RESET\r")]
    public void AnAdapterRestartOrPowerAlertIsSaidPlainly(string reply)
    {
        ElmResponseParseResult r = Parse("010C", reply);

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.AdapterReset));
        Assert.That(r.Responders, Is.Empty);
        Assert.That(r.ErrorDetail, Does.Contain("adapter"));
    }

    private static byte[] Payload(ElmResponseParseResult r, int index) => r.Responders[index].ApplicationPayload.ToArray();

    private static ElmResponseParseResult Parse(string command, string reply) =>
        ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? op) ? op! : throw new ArgumentException(command),
            reply);
}
