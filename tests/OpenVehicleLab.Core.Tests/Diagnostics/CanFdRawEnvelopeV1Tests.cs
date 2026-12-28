using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAN FD frames as raw bytes. All frames are invented.</summary>
[TestFixture]
public sealed class CanFdRawEnvelopeV1Tests
{
    private static ImmutableArray<byte> Bytes(int length) => [.. Enumerable.Range(0, length).Select(static i => (byte)i)];

    private static CanFdRawEnvelopeV1 Frame(int length, bool fd = true, bool brs = false, bool esi = false, uint id = 0x123, bool extended = false) =>
        new(1, id, extended, fd, brs, esi, false, Bytes(length));

    [Test]
    public void EveryValidLengthSurvivesARoundTrip([Values(0, 1, 2, 3, 4, 5, 6, 7, 8, 12, 16, 20, 24, 32, 48, 64)] int length)
    {
        var frame = new CanFdRawEnvelopeV1(3, 0x18DAF110, true, true, true, true, false, Bytes(length));
        OwnedBytes encoded = frame.Encode();
        CanFdRawEnvelopeV1 read = CanFdRawEnvelopeV1.Decode(encoded);

        Assert.Multiple(() =>
        {
            Assert.That(encoded.FormatId, Is.EqualTo("ovl.canfd.raw.v1"));
            Assert.That(encoded.AsSpan()[..8].ToArray(), Is.EqualTo("OVLCFD1\0"u8.ToArray()));
            Assert.That(read.Data, Is.EqualTo(frame.Data).AsCollection);
            Assert.That((read.BusId, read.CanId, read.IsExtended, read.IsFdFrame, read.BitRateSwitch, read.ErrorStateIndicator, read.IsErrorFrame),
                Is.EqualTo(((ushort)3, 0x18DAF110u, true, true, true, true, false)));
        });
    }

    [TestCase(9)]
    [TestCase(13)]
    [TestCase(63)]
    [TestCase(65)]
    public void AnImpossibleLengthIsRefused(int length) => Assert.That(() => Frame(length), Throws.InstanceOf<ArgumentException>());

    [Test]
    public void AClassicFrameHoldsAtMostEightBytesAndHasNoFdFlags()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => Frame(12, fd: false), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => Frame(8, fd: false, brs: true), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => Frame(8, fd: false, esi: true), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => Frame(8, fd: false), Throws.Nothing);
        });
    }

    [Test]
    public void ABadBusIdOrIdentifierIsRefused()
    {
        Assert.Multiple(() =>
        {
            Assert.That(() => new CanFdRawEnvelopeV1(0, 1, false, true, false, false, false, []), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => Frame(1, id: 0x800), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => Frame(1, id: 0x2000_0000, extended: true), Throws.InstanceOf<ArgumentException>());
            Assert.That(() => new CanFdRawEnvelopeV1(1, 1, false, true, false, false, false, default), Throws.InstanceOf<ArgumentException>());
        });
    }

    [TestCase(0, (byte)'X', TestName = "wrong magic")]
    [TestCase(8, (byte)2, TestName = "unknown version")]
    [TestCase(9, (byte)0x22, TestName = "unknown flag")]
    [TestCase(9, (byte)0x04, TestName = "bit rate switch without FD")]
    [TestCase(14, (byte)0x01, TestName = "identifier too large for 11 bits")]
    [TestCase(16, (byte)9, TestName = "length that does not match")]
    public void ADamagedEnvelopeIsRefused(int index, byte value)
    {
        byte[] bytes = Frame(8).Encode().AsSpan().ToArray();
        bytes[index] = value;

        Assert.Throws<InvalidDataException>(() => CanFdRawEnvelopeV1.Decode(OwnedBytes.CopyFrom(CanFdRawEnvelopeV1.FormatId, bytes)));
    }

    [Test]
    public void ATruncatedEnvelopeOrAnotherFormatIsRefused()
    {
        byte[] bytes = Frame(64).Encode().AsSpan().ToArray();
        Assert.Multiple(() =>
        {
            Assert.That(() => CanFdRawEnvelopeV1.Decode(OwnedBytes.CopyFrom(CanFdRawEnvelopeV1.FormatId, bytes.AsSpan(0, 10))), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => CanFdRawEnvelopeV1.Decode(OwnedBytes.CopyFrom(CanFdRawEnvelopeV1.FormatId, [.. bytes, 0])), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => CanFdRawEnvelopeV1.Decode(OwnedBytes.CopyFrom(CanRawEnvelopeV1.FormatId, bytes)), Throws.InstanceOf<InvalidDataException>());
        });
    }
}
