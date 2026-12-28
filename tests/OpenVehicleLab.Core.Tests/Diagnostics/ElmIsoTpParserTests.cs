using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>
/// T05 / N3 / R-F9: ISO-TP reassembly must never report a truncated multi-frame reply as Ok, and PCI bytes must
/// never appear in an application payload. Mirrors isotp_assembly cases in fixtures/synthetic/an1-reference/framing_expected.json.
/// </summary>
[TestFixture]
public sealed class ElmIsoTpParserTests
{
    [Test]
    public void LoneFirstFrameIsTruncatedNotOk()
    {
        // fixture: first-frame-only-truncated (declared 10 bytes, no consecutive frames)
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs,
            "7E8 10 0A 43 04 01 33 01 34\r");

        Assert.That(r.Status, Is.Not.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders, Is.Empty);
        Assert.That(r.ErrorDetail, Does.Contain("TruncatedMultiFrame"));
    }

    [Test]
    public void LoneFirstFrameNeverLeaksPciBytesIntoPayload()
    {
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs,
            "7E8 10 0A 43 04 01 33 01 34\r");

        // No responder may carry the 0x10 0x0A PCI bytes as application data.
        foreach (ElmParsedResponderPayload responder in r.Responders)
        {
            Assert.That(responder.ApplicationPayload.ToArray(), Does.Not.Contain((byte)0x10));
        }
    }

    [Test]
    public void CompleteMultiFrameStillAssembles()
    {
        // fixture: multi-frame-padded (declared 10 bytes, both frames present)
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs,
            "7E8 10 0A 43 04 01 33 01 34\r7E8 21 02 00 02 01 55 55 55\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders[0].ApplicationPayload.ToArray(),
            Is.EqualTo(new byte[] { 0x43, 0x04, 0x01, 0x33, 0x01, 0x34, 0x02, 0x00, 0x02, 0x01 }));
    }

    [Test]
    public void MissingTailIsTruncatedMultiFrame()
    {
        // fixture: consecutive-missing-tail (declared 15, only 13 bytes arrive)
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.ReadStoredDtcs,
            "7E8 10 0F 43 04 01 33 01 34\r7E8 21 02 00 02 01 55 55 55\r");

        Assert.That(r.Status, Is.Not.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders, Is.Empty);
        Assert.That(r.ErrorDetail, Does.Contain("Truncated"));
    }

    [Test]
    public void ErrorTokenWithValidDataKeepsDataAndFlagsPartialAdapterError()
    {
        // N4 / R-F10: valid data must not be dropped; the adapter error is recorded and the result is not Ok.
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.PolledMeasurementOperations.First(o => o.WireCommand == "010C"),
            "7E8 04 41 0C 1A F8\rCAN ERROR\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.PartialWithAdapterError));
        Assert.That(r.Responders, Has.Length.EqualTo(1));
        Assert.That(r.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
        Assert.That(r.ErrorDetail, Does.Contain("CAN ERROR"));
    }

    [Test]
    public void IdenticalHeaderlessLinesFromDistinctRespondersAreNotMerged()
    {
        // N5 / R-F11: headerless lines get ordinal keys in line order (deterministic, never merged).
        // fixture: identical-headerless-lines
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.PolledMeasurementOperations.First(o => o.WireCommand == "010C"),
            "41 0C 1A F8\r41 0C 1A F8\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders, Has.Length.EqualTo(2));
        Assert.That(r.Responders.All(static x => x.SourceEcu is null), Is.True);
    }

    [Test]
    public void SingleFrameWithCanHeaderStillParses()
    {
        // fixture: single-frame (0x04 length byte, Ok, payload 41 0C 1A F8)
        ElmResponseParseResult r = ElmResponseParser.ParseDiagnosticExchange(
            ElmOperationPolicy.PolledMeasurementOperations.First(o => o.WireCommand == "010C"),
            "7E8 04 41 0C 1A F8 00 00\r");

        Assert.That(r.Status, Is.EqualTo(ElmResponseStatus.Ok));
        Assert.That(r.Responders[0].ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x0C, 0x1A, 0xF8 }));
    }
}
