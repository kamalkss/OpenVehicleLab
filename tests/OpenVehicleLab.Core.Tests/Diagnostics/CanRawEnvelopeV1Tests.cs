using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
public sealed class CanRawEnvelopeV1Tests
{
    [Test]
    public void EncodeDecodePreservesStandardAndExtendedAndRtrFramesBitForBit()
    {
        var std = new CanRawEnvelopeV1(
            busId: 1,
            canId: 0x7DF,
            isExtended: false,
            isRemoteRequest: false,
            isErrorFrame: false,
            dlc: 8,
            data: [0x02, 0x01, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00]);
        OwnedBytes stdOwned = std.Encode();
        Assert.That(stdOwned.FormatId, Is.EqualTo(CanRawEnvelopeV1.FormatId));
        CanRawEnvelopeV1 decodedStd = CanRawEnvelopeV1.Decode(stdOwned);
        Assert.That(decodedStd.BusId, Is.EqualTo((ushort)1));
        Assert.That(decodedStd.CanId, Is.EqualTo(0x7DFU));
        Assert.That(decodedStd.IsExtended, Is.False);
        Assert.That(decodedStd.Dlc, Is.EqualTo((byte)8));
        Assert.That(decodedStd.Data.ToArray(), Is.EqualTo(std.Data.ToArray()));

        var extRtr = new CanRawEnvelopeV1(
            busId: 2,
            canId: 0x18DAF110,
            isExtended: true,
            isRemoteRequest: true,
            isErrorFrame: false,
            dlc: 4,
            data: []);
        CanRawEnvelopeV1 decodedRtr = CanRawEnvelopeV1.Decode(extRtr.Encode());
        Assert.That(decodedRtr.CanId, Is.EqualTo(0x18DAF110U));
        Assert.That(decodedRtr.IsExtended, Is.True);
        Assert.That(decodedRtr.IsRemoteRequest, Is.True);
        Assert.That(decodedRtr.Dlc, Is.EqualTo((byte)4));
        Assert.That(decodedRtr.Data.Length, Is.EqualTo(0));
    }

    [Test]
    public void RejectsInvalidCanIdsDlcAndCorruptEnvelopes()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CanRawEnvelopeV1(0, 0x100, false, false, false, 1, [0x01]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CanRawEnvelopeV1(1, 0x800, false, false, false, 1, [0x01]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CanRawEnvelopeV1(1, 0x2000_0000, true, false, false, 1, [0x01]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new CanRawEnvelopeV1(1, 0x100, false, false, false, 9, [0x01, 2, 3, 4, 5, 6, 7, 8, 9]));
        Assert.Throws<ArgumentException>(() =>
            new CanRawEnvelopeV1(1, 0x100, false, true, false, 4, [1, 2, 3, 4]));
        Assert.Throws<ArgumentException>(() =>
            new CanRawEnvelopeV1(1, 0x100, false, true, true, 0, []));

        var wrongFormat = OwnedBytes.CopyFrom("ovl.other.v1", [0x01, 0x02]);
        Assert.Throws<InvalidDataException>(() => CanRawEnvelopeV1.Decode(wrongFormat));

        byte[] raw = new CanRawEnvelopeV1(1, 0x100, false, false, false, 2, [0xAA, 0xBB]).Encode().AsSpan().ToArray();
        raw[8] = 99; // bad version
        Assert.Throws<InvalidDataException>(() =>
            CanRawEnvelopeV1.Decode(OwnedBytes.CopyFrom(CanRawEnvelopeV1.FormatId, raw)));
    }
}
