using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Doip;

/// <summary>The only ISO 13400-2 payload types this code knows. Every other type is refused.</summary>
public enum DoipPayloadType : ushort
{
    VehicleIdentificationRequest = 0x0001,
    VehicleAnnouncement = 0x0004,
    RoutingActivationRequest = 0x0005,
    RoutingActivationResponse = 0x0006,
    DiagnosticMessage = 0x8001,
    DiagnosticPositiveAck = 0x8002,
    DiagnosticNegativeAck = 0x8003,
}

/// <summary>
/// One DoIP message. A vehicle number never survives in it: the number and the entity and group identification of an
/// announcement are zeroed here, and so is number-shaped text in a diagnostic reply.
/// </summary>
public sealed class DoipFrame
{
    private const int VinLength = 17;

    public DoipFrame(DoipPayloadType payloadType, ImmutableArray<byte> payload)
    {
        int length = payload.IsDefault ? -1 : payload.Length;
        bool fits = payloadType switch
        {
            DoipPayloadType.VehicleIdentificationRequest => length == 0,
            DoipPayloadType.VehicleAnnouncement => length is 32 or 33,
            DoipPayloadType.RoutingActivationRequest => length is 7 or 11 && payload[2] == 0x00,
            DoipPayloadType.RoutingActivationResponse => length is 9 or 13,
            DoipPayloadType.DiagnosticMessage => length is >= 5 and <= DoipCodec.MaxPayloadLength,
            DoipPayloadType.DiagnosticPositiveAck or DoipPayloadType.DiagnosticNegativeAck => length is >= 5 and <= DoipCodec.MaxPayloadLength,
            _ => false,
        };
        if (!fits)
        {
            throw new ArgumentException($"A payload of {length} bytes is not a supported {payloadType} message.", nameof(payload));
        }

        PayloadType = payloadType;
        Payload = WithoutVehicleNumbers(payloadType, payload);
    }

    public DoipPayloadType PayloadType { get; }

    public ImmutableArray<byte> Payload { get; }

    public override string ToString() => $"{PayloadType}, {Payload.Length} bytes";

    private static ImmutableArray<byte> WithoutVehicleNumbers(DoipPayloadType type, ImmutableArray<byte> payload)
    {
        if (type is DoipPayloadType.VehicleIdentificationRequest
            or DoipPayloadType.RoutingActivationRequest
            or DoipPayloadType.RoutingActivationResponse)
        {
            return payload;
        }

        byte[] bytes = [.. payload.AsSpan()];
        if (type == DoipPayloadType.VehicleAnnouncement)
        {
            // Vehicle number (17), then after the logical address: entity and group identification (6 each).
            bytes.AsSpan(0, VinLength).Clear();
            bytes.AsSpan(19, 12).Clear();
            return ImmutableArray.Create<byte>(bytes.AsSpan());
        }

        // Source and target address come first; an acknowledge has a code and may then repeat the message.
        Span<byte> data = bytes.AsSpan(4);
        if (data is [0x62, 0xF1, 0x90, ..] or [0x62, 0xF8, 0x02, ..])
        {
            data[3..].Clear();
        }
        else if (data is [0x49, 0x02, ..])
        {
            data[2..].Clear();
        }

        ClearVinShapedText(data);
        return ImmutableArray.Create<byte>(bytes.AsSpan());
    }

    /// <summary>Zeroes every run of 17 or more letters and digits (no I, O, Q) that has both a letter and a digit.</summary>
    private static void ClearVinShapedText(Span<byte> data)
    {
        int start = 0;
        bool letter = false, digit = false;
        for (int i = 0; i <= data.Length; i++)
        {
            char c = i < data.Length ? char.ToUpperInvariant((char)data[i]) : '\0';
            if (char.IsAsciiLetterOrDigit(c) && c is not ('I' or 'O' or 'Q'))
            {
                letter |= char.IsAsciiLetter(c);
                digit |= char.IsAsciiDigit(c);
                continue;
            }

            if (i - start >= VinLength && letter && digit)
            {
                data[start..i].Clear();
            }

            start = i + 1;
            letter = digit = false;
        }
    }
}

/// <summary>What an announcement says, without the vehicle number or the entity and group identification.</summary>
public sealed record DoipVehicleAnnouncement(ushort LogicalAddress, byte FurtherAction)
{
    /// <summary>Always true: the number is never read.</summary>
    public bool VinOmitted { get; } = true;
}

public sealed record DoipRoutingResponse(ushort TesterAddress, ushort EntityAddress, byte ResponseCode);

/// <summary>Builds and reads the message bodies. There is no socket: nothing here sends anything.</summary>
public static class DoipMessages
{
    public static DoipFrame VehicleIdentificationRequest() => new(DoipPayloadType.VehicleIdentificationRequest, []);

    /// <summary>Routing activation of type 0, the default diagnostic one. No other type can be built.</summary>
    public static DoipFrame RoutingActivationRequest(ushort testerAddress)
    {
        if (!DoipReadOnlyGuard.IsTester(testerAddress))
        {
            throw new ArgumentOutOfRangeException(nameof(testerAddress), testerAddress, "A tester address is 0x0E00 to 0x0EFF.");
        }

        byte[] payload = new byte[7];
        BinaryPrimitives.WriteUInt16BigEndian(payload, testerAddress);
        return new DoipFrame(DoipPayloadType.RoutingActivationRequest, ImmutableArray.Create<byte>(payload.AsSpan()));
    }

    public static DoipVehicleAnnouncement ReadAnnouncement(DoipFrame frame)
    {
        ReadOnlySpan<byte> payload = Body(frame, DoipPayloadType.VehicleAnnouncement);
        return new DoipVehicleAnnouncement(BinaryPrimitives.ReadUInt16BigEndian(payload[17..]), payload[31]);
    }

    public static DoipRoutingResponse ReadRoutingResponse(DoipFrame frame)
    {
        ReadOnlySpan<byte> payload = Body(frame, DoipPayloadType.RoutingActivationResponse);
        return new DoipRoutingResponse(
            BinaryPrimitives.ReadUInt16BigEndian(payload), BinaryPrimitives.ReadUInt16BigEndian(payload[2..]), payload[4]);
    }

    private static ReadOnlySpan<byte> Body(DoipFrame frame, DoipPayloadType type)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return frame.PayloadType == type
            ? frame.Payload.AsSpan()
            : throw new ArgumentException($"Expected {type} but found {frame.PayloadType}.", nameof(frame));
    }
}
