using NUnit.Framework;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Protocol.Tests.Framing;

[TestFixture]
public sealed class CobsCodecTests
{
    [Test]
    public void RoundTripsBoundaryCasesIncluding254ByteRunsAndMaxFrame()
    {
        byte[][] cases =
        [
            [],
            [0x00],
            [0x00, 0x00],
            [0x11, 0x22, 0x00, 0x33],
            Enumerable.Repeat((byte)0xAB, 254).ToArray(),
            Enumerable.Repeat((byte)0x5A, WireConstants.MaxDecodedFrameBytes).ToArray()
        ];

        byte[] encoded = new byte[WireConstants.MaxCobsEncodedBytes];
        byte[] decoded = new byte[WireConstants.MaxDecodedFrameBytes];

        foreach (byte[] input in cases)
        {
            WireParseStatus encStatus = CobsCodec.Encode(input, encoded, out int encLen);
            Assert.That(encStatus, Is.EqualTo(WireParseStatus.Ok));
            Assert.That(encoded.AsSpan(0, encLen).Contains((byte)0x00), Is.False);

            WireParseStatus decStatus = CobsCodec.Decode(encoded.AsSpan(0, encLen), decoded, out int decLen);
            Assert.That(decStatus, Is.EqualTo(WireParseStatus.Ok));
            Assert.That(decoded.AsSpan(0, decLen).ToArray(), Is.EqualTo(input));
        }
    }

    [Test]
    public void RejectsMalformedCobsAndEmptyInput()
    {
        byte[] output = new byte[16];
        Assert.That(CobsCodec.Decode([], output, out _), Is.EqualTo(WireParseStatus.MalformedCobs));
        Assert.That(CobsCodec.Decode([0x00, 0x01], output, out _), Is.EqualTo(WireParseStatus.MalformedCobs));
        Assert.That(CobsCodec.Decode([0x05, 0x11, 0x22], output, out _), Is.EqualTo(WireParseStatus.MalformedCobs));
        Assert.That(CobsCodec.Decode([0x03, 0x11, 0x00], output, out _), Is.EqualTo(WireParseStatus.MalformedCobs));
    }
}
