using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Doip;

/// <summary>The 8-byte ISO 13400-2 header, big-endian, around a bounded payload.</summary>
public static class DoipCodec
{
    public const byte ProtocolVersion = 0x02;
    public const byte InverseProtocolVersion = 0xFD;
    public const int HeaderLength = 8;
    public const int MaxPayloadLength = 64 * 1024;

    /// <summary>
    /// The bytes of one message. A diagnostic message is encoded only when it is a reply or a read that
    /// <see cref="DoipReadOnlyGuard"/> allows, so no write can be framed even by building the frame by hand.
    /// </summary>
    public static byte[] Encode(DoipFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ReadOnlySpan<byte> payload = frame.Payload.AsSpan();
        if (frame.PayloadType == DoipPayloadType.DiagnosticMessage
            && payload[4] is not (0x59 or 0x61 or 0x62 or 0x7F)
            && DoipReadOnlyGuard.Refusal(
                BinaryPrimitives.ReadUInt16BigEndian(payload), BinaryPrimitives.ReadUInt16BigEndian(payload[2..]), payload[4..]) is { } refusal)
        {
            throw new InvalidOperationException(refusal);
        }

        byte[] bytes = new byte[HeaderLength + payload.Length];
        bytes[0] = ProtocolVersion;
        bytes[1] = InverseProtocolVersion;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), (ushort)frame.PayloadType);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), (uint)payload.Length);
        payload.CopyTo(bytes.AsSpan(HeaderLength));
        return bytes;
    }

    /// <summary>Reads exactly one message. Anything else is refused with <see cref="InvalidDataException"/>.</summary>
    public static DoipFrame Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < HeaderLength || bytes[0] != ProtocolVersion || bytes[1] != InverseProtocolVersion)
        {
            throw new InvalidDataException("Not an ISO 13400-2 version 2 header.");
        }

        uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        if (length > MaxPayloadLength || length != bytes.Length - HeaderLength)
        {
            throw new InvalidDataException("The declared payload length is too large or does not match the message.");
        }

        try
        {
            return new DoipFrame((DoipPayloadType)BinaryPrimitives.ReadUInt16BigEndian(bytes[2..]), ImmutableArray.Create(bytes[HeaderLength..]));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(ex.Message, ex);
        }
    }
}
