using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class ObdRawEnvelopeV1Tests
{
    [Test]
    public void EncodeAndTryDecodeRoundTripsCompletePayloadAndAbsentPayloads()
    {
        var complete = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            ProvenanceVerification.SyntheticDeclared,
            "7E8",
            requestedService: 0x02,
            requestedParameter: 0x05,
            requestedFrame: 0x00,
            transportContext: "synthetic-iso15765-4",
            applicationPayload: [0x42, 0x05, 0x00, 0x7D]);

        OwnedBytes encoded = complete.Encode();
        Assert.That(encoded.FormatId, Is.EqualTo(ObdRawEnvelopeV1.FormatId));
        Assert.That(ObdRawEnvelopeV1.TryDecode(encoded, out ObdRawEnvelopeV1? decoded, out string? error), Is.True, error);
        Assert.That(decoded, Is.Not.Null);
        Assert.That(decoded!.PayloadKind, Is.EqualTo(ObdRawPayloadKind.CompleteApplicationPayload));
        Assert.That(decoded.EcuVerification, Is.EqualTo(ProvenanceVerification.SyntheticDeclared));
        Assert.That(decoded.SourceEcu, Is.EqualTo("7E8"));
        Assert.That(decoded.RequestedService, Is.EqualTo((byte)0x02));
        Assert.That(decoded.RequestedParameter, Is.EqualTo((byte)0x05));
        Assert.That(decoded.RequestedFrame, Is.EqualTo((byte)0x00));
        Assert.That(decoded.TransportContext, Is.EqualTo("synthetic-iso15765-4"));
        Assert.That(decoded.ApplicationPayload.ToArray(), Is.EqualTo(new byte[] { 0x42, 0x05, 0x00, 0x7D }));

        var timeout = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.QueryTimeout,
            ProvenanceVerification.Unverified,
            "7E9",
            requestedService: 0x01,
            requestedParameter: 0x0C,
            requestedFrame: null,
            transportContext: null,
            applicationPayload: []);

        Assert.That(ObdRawEnvelopeV1.TryDecode(timeout.Encode(), out ObdRawEnvelopeV1? decodedTimeout, out _), Is.True);
        Assert.That(decodedTimeout!.PayloadKind, Is.EqualTo(ObdRawPayloadKind.QueryTimeout));
        Assert.That(decodedTimeout.ApplicationPayload, Is.Empty);
    }

    [Test]
    public void TryDecodeRejectsWrongFormatTruncatedTrailingGarbageInvalidFlagsAndBadUtf8()
    {
        OwnedBytes wrongFormat = OwnedBytes.CopyFrom("other.format", [1, 2, 3]);
        Assert.That(ObdRawEnvelopeV1.TryDecode(wrongFormat, out _, out string? fmtErr), Is.False);
        Assert.That(fmtErr, Does.Contain("Unexpected payload format"));

        byte[] valid = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            ProvenanceVerification.SyntheticDeclared,
            "7E8",
            0x01,
            0x05,
            null,
            "ctx",
            [0x41, 0x05, 0x3C]).Encode().AsSpan().ToArray();

        Assert.That(ObdRawEnvelopeV1.TryDecode(valid.AsSpan(0, 10), out _, out _), Is.False);
        Assert.That(ObdRawEnvelopeV1.TryDecode([.. valid, 0x00], out _, out _), Is.False);

        byte[] badFlags = [.. valid];
        badFlags[11] |= 0x80;
        Assert.That(ObdRawEnvelopeV1.TryDecode(badFlags, out _, out _), Is.False);

        byte[] badMagic = [.. valid];
        badMagic[0] = (byte)'X';
        Assert.That(ObdRawEnvelopeV1.TryDecode(badMagic, out _, out _), Is.False);

        byte[] badUtf8 = [.. valid];
        badUtf8[22] = 0xFF; // invalid UTF-8 inside sourceEcu
        Assert.That(ObdRawEnvelopeV1.TryDecode(badUtf8, out _, out _), Is.False);
    }
}
