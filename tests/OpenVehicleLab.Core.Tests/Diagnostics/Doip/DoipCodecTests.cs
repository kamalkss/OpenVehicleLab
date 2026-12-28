using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Doip;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Doip;

/// <summary>ISO 13400 framing without any socket. Every byte, address and the vehicle number are invented.</summary>
[TestFixture]
public sealed class DoipCodecTests
{
    private const string InventedVin = "1HGCM82633A004352";

    private static byte[] Raw(ushort type, params byte[] payload)
    {
        byte[] bytes = new byte[8 + payload.Length];
        bytes[0] = 0x02;
        bytes[1] = 0xFD;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), type);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(bytes, 8);
        return bytes;
    }

    private static byte[] Announcement() =>
        Raw(0x0004, [.. Encoding.ASCII.GetBytes(InventedVin), 0x00, 0x10, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 0x00]);

    [Test]
    public void TheHeaderIsBigEndianAndRoundTrips()
    {
        byte[] request = DoipCodec.Encode(DoipMessages.RoutingActivationRequest(0x0E00));

        Assert.That(Convert.ToHexString(request), Is.EqualTo("02FD0005000000070E000000000000"));
        DoipFrame read = DoipCodec.Decode(request);
        Assert.That((read.PayloadType, read.Payload.Length), Is.EqualTo((DoipPayloadType.RoutingActivationRequest, 7)));
        Assert.That(Convert.ToHexString(DoipCodec.Encode(DoipMessages.VehicleIdentificationRequest())), Is.EqualTo("02FD000100000000"));
    }

    [Test]
    public void ABadHeaderIsRefused()
    {
        byte[] good = Raw(0x0001);
        byte[] With(int index, byte value)
        {
            byte[] bytes = [.. good];
            bytes[index] = value;
            return bytes;
        }

        Assert.Multiple(() =>
        {
            Assert.That(() => DoipCodec.Decode(With(0, 0x03)), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => DoipCodec.Decode(With(1, 0xFC)), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => DoipCodec.Decode(With(7, 1)), Throws.InstanceOf<InvalidDataException>(), "declared length");
            Assert.That(() => DoipCodec.Decode(good.AsSpan(0, 7)), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => DoipCodec.Decode(Raw(0x4001)), Throws.InstanceOf<InvalidDataException>(), "unsupported type");
            Assert.That(() => DoipCodec.Decode(Raw(0x8001, new byte[DoipCodec.MaxPayloadLength + 1])), Throws.InstanceOf<InvalidDataException>());
            Assert.That(() => DoipCodec.Decode(Raw(0x0006, 0, 0)), Throws.InstanceOf<InvalidDataException>(), "too short for its type");
        });
    }

    [Test]
    public void OnlyTheDefaultRoutingActivationExists()
    {
        Assert.That(() => DoipCodec.Decode(Raw(0x0005, 0x0E, 0x00, 0xE0, 0, 0, 0, 0)), Throws.InstanceOf<InvalidDataException>());
        Assert.That(() => DoipMessages.RoutingActivationRequest(0x0001), Throws.InstanceOf<ArgumentException>());
    }

    [Test]
    public void TheVehicleNumberOfAnAnnouncementIsGoneAsSoonAsItIsRead()
    {
        DoipFrame frame = DoipCodec.Decode(Announcement());
        DoipVehicleAnnouncement announcement = DoipMessages.ReadAnnouncement(frame);

        Assert.Multiple(() =>
        {
            Assert.That((announcement.LogicalAddress, announcement.VinOmitted), Is.EqualTo(((ushort)0x0010, true)));
            Assert.That(Encoding.ASCII.GetString(frame.Payload.AsSpan()), Does.Not.Contain("HGCM"));
            Assert.That(frame.Payload.AsSpan(19, 12).ToArray(), Is.All.Zero, "entity and group identification");
            Assert.That(Encoding.ASCII.GetString(DoipCodec.Encode(frame)), Does.Not.Contain("HGCM"));
            Assert.That(announcement.ToString() + frame, Does.Not.Contain("HGCM"));
        });
    }

    [TestCase("62F190")]
    [TestCase("62F802")]
    [TestCase("4902")]
    [TestCase("62F1A0")]
    public void AVehicleNumberInAReplyIsBlankedToo(string header)
    {
        byte[] data = [0x00, 0x10, 0x0E, 0x00, .. Convert.FromHexString(header), .. Encoding.ASCII.GetBytes(InventedVin)];

        DoipFrame frame = DoipCodec.Decode(Raw(0x8001, data));

        Assert.That(Encoding.ASCII.GetString(frame.Payload.AsSpan()), Does.Not.Contain("HGCM"));
        Assert.That(frame.Payload, Has.Length.EqualTo(data.Length));
    }

    [TestCase("1902FF")]
    [TestCase("190A")]
    [TestCase("2101")]
    [TestCase("22F40C")]
    public void AReadMayBeSent(string uds)
    {
        Assert.That(DoipReadOnlyGuard.Refusal(0x0E00, 0x0010, Convert.FromHexString(uds)), Is.Null);
        DoipFrame frame = DoipReadOnlyGuard.Request(0x0E00, 0x0010, Convert.FromHexString(uds));
        Assert.That(Convert.ToHexString(DoipCodec.Encode(frame)), Does.EndWith("0E000010" + uds));
    }

    [TestCase("2EF19000")]
    [TestCase("2F010203")]
    [TestCase("2701")]
    [TestCase("3400440000")]
    [TestCase("14FFFFFF")]
    [TestCase("1002")]
    [TestCase("1101")]
    [TestCase("31010203")]
    [TestCase("22F190")]
    [TestCase("22F802")]
    [TestCase("22F40CF190")]
    [TestCase("0902")]
    [TestCase("04")]
    [TestCase("")]
    public void EverythingElseIsRefusedAndCannotBeEncoded(string uds)
    {
        byte[] request = Convert.FromHexString(uds);

        Assert.That(DoipReadOnlyGuard.Refusal(0x0E00, 0x0010, request), Is.Not.Null);
        Assert.That(() => DoipReadOnlyGuard.Request(0x0E00, 0x0010, request), Throws.InvalidOperationException);
        if (request.Length > 0)
        {
            // Not even by making the frame by hand.
            ImmutableArray<byte> payload = [0x0E, 0x00, 0x00, 0x10, .. request];
            Assert.That(() => DoipCodec.Encode(new DoipFrame(DoipPayloadType.DiagnosticMessage, payload)), Throws.InvalidOperationException);
        }
    }

    [TestCase(0x0DFF, 0x0010, TestName = "not a tester")]
    [TestCase(0x0F00, 0x0010, TestName = "outside the tester range we use")]
    [TestCase(0x0E00, 0x0000, TestName = "reserved")]
    [TestCase(0x0E00, 0x0E80, TestName = "test equipment")]
    [TestCase(0x0E00, 0x8000, TestName = "reserved upper range")]
    [TestCase(0x0E00, 0xE000, TestName = "functional broadcast")]
    [TestCase(0x0E00, 0xFFFF, TestName = "reserved end")]
    [TestCase(0x0E00, 0x0053, TestName = "Honda airbag number")]
    [TestCase(0x0E00, 0x00B0, TestName = "Honda camera number")]
    [TestCase(0x0E00, 0x0780, TestName = "Toyota airbag number")]
    public void AForbiddenAddressIsRefused(int source, int target) =>
        Assert.That(DoipReadOnlyGuard.Refusal((ushort)source, (ushort)target, [0x22, 0xF4, 0x0C]), Is.Not.Null);
}
