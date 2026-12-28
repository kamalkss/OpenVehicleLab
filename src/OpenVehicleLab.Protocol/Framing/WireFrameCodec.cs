using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Protocol.Integrity;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;

namespace OpenVehicleLab.Protocol.Framing;

/// <summary>
/// Stateless OVL-WIRE-1 frame and message encoder/decoder enforcing strict validation order
/// and explicit little-endian byte representation.
/// </summary>
public static class WireFrameCodec
{
    private const ulong MaxSignedInt64 = long.MaxValue;

    public static WireParseStatus EncodeMessage(
        WireMessage message,
        ulong bootId,
        ulong transportSequence,
        ulong deviceTicks,
        Span<byte> wireDestination,
        out int wireBytesWritten) =>
        EncodeMessage(
            message,
            bootId,
            transportSequence,
            deviceTicks,
            wireDestination,
            out wireBytesWritten,
            WireConstants.ProtocolMinor);

    public static WireParseStatus EncodeMessage(
        WireMessage message,
        ulong bootId,
        ulong transportSequence,
        ulong deviceTicks,
        Span<byte> wireDestination,
        out int wireBytesWritten,
        byte protocolMinor)
    {
        ArgumentNullException.ThrowIfNull(message);
        wireBytesWritten = 0;

        if (!IsSupportedProtocolMinor(protocolMinor))
        {
            return WireParseStatus.UnsupportedVersion;
        }

        Span<byte> payloadBuf = stackalloc byte[WireConstants.MaxPayloadBytes];
        WireMessageType msgType;
        int payloadLen;

        switch (message)
        {
            case HelloMessage hello:
                if (!ValidateHelloFields(hello, protocolMinor))
                {
                    return WireParseStatus.InvalidPayload;
                }

                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[0..8], hello.TickFrequencyHz);
                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[8..16], hello.ResolutionTicks);
                BinaryPrimitives.WriteUInt16LittleEndian(payloadBuf[16..18], hello.CapabilityFlags);
                payloadBuf[18] = hello.OriginTag;
                payloadBuf[19] = 0;
                msgType = WireMessageType.Hello;
                payloadLen = WireConstants.HelloPayloadBytes;
                break;

            case SyntheticObservationMessage obs:
                if (obs.ObservationSequence == 0 || obs.ChannelId == 0 ||
                    obs.FormatTag != WireConstants.FormatSyntheticRawV1 ||
                    obs.RawPayload.IsDefault || obs.RawPayload.Length != WireConstants.SyntheticRawV1Bytes)
                {
                    return WireParseStatus.InvalidPayload;
                }

                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[0..8], obs.ObservationSequence);
                BinaryPrimitives.WriteUInt16LittleEndian(payloadBuf[8..10], obs.ChannelId);
                payloadBuf[10] = obs.FormatTag;
                payloadBuf[11] = 0;
                obs.RawPayload.AsSpan().CopyTo(payloadBuf[12..]);
                msgType = WireMessageType.SyntheticObservation;
                payloadLen = WireConstants.SyntheticObservationHeaderBytes + obs.RawPayload.Length;
                break;

            case DeviceStatusMessage status:
                uint rawState = (uint)status.DeviceState;
                if (rawState is < 1U or > 4U)
                {
                    return WireParseStatus.InvalidPayload;
                }

                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[0..8], status.EmittedObservations);
                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[8..16], status.DroppedObservations);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[16..20], status.QueueHighWatermark);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[20..24], rawState);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[24..28], 0);
                msgType = WireMessageType.DeviceStatus;
                payloadLen = WireConstants.DeviceStatusPayloadBytes;
                break;

            case ErrorMessage err:
                if (err.ErrorCode == 0)
                {
                    return WireParseStatus.InvalidPayload;
                }

                BinaryPrimitives.WriteUInt16LittleEndian(payloadBuf[0..2], err.ErrorCode);
                BinaryPrimitives.WriteUInt16LittleEndian(payloadBuf[2..4], err.DetailCode);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[4..8], 0);
                msgType = WireMessageType.Error;
                payloadLen = WireConstants.ErrorPayloadBytes;
                break;

            case CanFrameObservationMessage can:
                if (protocolMinor < WireConstants.ProtocolMinorV11)
                {
                    return WireParseStatus.InvalidMessageType;
                }

                int expectedCanDataLen = can.CanOptions.HasFlag(CanFrameOptions.RemoteTransmissionRequest) ? 0 : can.Dlc;
                if (!ValidateCanFields(can.ObservationSequence, can.BusId, can.CanId, can.CanOptions, can.Dlc, can.Data, expectedCanDataLen))
                {
                    return WireParseStatus.InvalidPayload;
                }

                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[0..8], can.ObservationSequence);
                BinaryPrimitives.WriteUInt16LittleEndian(payloadBuf[8..10], can.BusId);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[10..14], can.CanId);
                payloadBuf[14] = (byte)can.CanOptions;
                payloadBuf[15] = can.Dlc;
                if (expectedCanDataLen > 0)
                {
                    can.Data.AsSpan().CopyTo(payloadBuf[WireConstants.CanFrameHeaderBytes..]);
                }
                msgType = WireMessageType.CanFrameObservation;
                payloadLen = WireConstants.CanFrameHeaderBytes + expectedCanDataLen;
                break;

            case ClockHeartbeatMessage hb:
                if (protocolMinor < WireConstants.ProtocolMinorV11)
                {
                    return WireParseStatus.InvalidMessageType;
                }

                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[0..8], hb.EmittedObservations);
                BinaryPrimitives.WriteUInt64LittleEndian(payloadBuf[8..16], hb.DroppedRingFrames);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[16..20], hb.TwaiRxMissedCount);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[20..24], hb.TwaiRxOverrunCount);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[24..28], hb.TwaiBusErrorCount);
                BinaryPrimitives.WriteUInt32LittleEndian(payloadBuf[28..32], hb.QueueHighWatermark);
                msgType = WireMessageType.ClockHeartbeat;
                payloadLen = WireConstants.ClockHeartbeatPayloadBytes;
                break;

            default:
                return WireParseStatus.InvalidMessageType;
        }

        if (bootId == 0 || transportSequence == 0)
        {
            return WireParseStatus.InvalidHeader;
        }

        Span<byte> decoded = stackalloc byte[WireConstants.MaxDecodedFrameBytes];
        decoded[0] = WireConstants.ProtocolMajor;
        decoded[1] = protocolMinor;
        decoded[2] = (byte)msgType;
        decoded[3] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(decoded[4..6], checked((ushort)payloadLen));
        BinaryPrimitives.WriteUInt16LittleEndian(decoded[6..8], 0);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded[8..16], bootId);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded[16..24], transportSequence);
        BinaryPrimitives.WriteUInt64LittleEndian(decoded[24..32], deviceTicks);
        payloadBuf[..payloadLen].CopyTo(decoded[WireConstants.HeaderBytes..]);

        int bodyLen = WireConstants.HeaderBytes + payloadLen;
        uint crc = Crc32C.Compute(decoded[..bodyLen]);
        BinaryPrimitives.WriteUInt32LittleEndian(decoded[bodyLen..(bodyLen + WireConstants.CrcBytes)], crc);
        int decodedLen = bodyLen + WireConstants.CrcBytes;

        if (wireDestination.Length < 2)
        {
            return WireParseStatus.BufferTooSmall;
        }

        WireParseStatus cobsStatus = CobsCodec.Encode(decoded[..decodedLen], wireDestination[..^1], out int cobsLen);
        if (cobsStatus != WireParseStatus.Ok)
        {
            return cobsStatus;
        }

        wireDestination[cobsLen] = WireConstants.FrameDelimiter;
        wireBytesWritten = cobsLen + 1;
        return WireParseStatus.Ok;
    }

    public static WireParseResult DecodeCobsFrame(ReadOnlySpan<byte> cobsBytes) =>
        DecodeCobsFrame(cobsBytes, WireConstants.ProtocolMinor);

    public static WireParseResult DecodeCobsFrame(ReadOnlySpan<byte> cobsBytes, byte maxSupportedMinor)
    {
        // 1. Enforce encoded limit
        if (cobsBytes.Length > WireConstants.MaxCobsEncodedBytes)
        {
            return new WireParseResult(WireParseStatus.FrameTooLarge, default, null);
        }

        // 2. Decode COBS into bounded stack buffer
        Span<byte> decoded = stackalloc byte[WireConstants.MaxDecodedFrameBytes];
        WireParseStatus cobsStatus = CobsCodec.Decode(cobsBytes, decoded, out int decodedLen);
        if (cobsStatus != WireParseStatus.Ok)
        {
            WireParseStatus mapped = cobsStatus == WireParseStatus.BufferTooSmall
                ? WireParseStatus.FrameTooLarge
                : WireParseStatus.MalformedCobs;
            return new WireParseResult(mapped, default, null);
        }

        // 3. Verify minimum decoded length (32B header + 4B CRC)
        if (decodedLen < WireConstants.MinDecodedFrameBytes)
        {
            return new WireParseResult(WireParseStatus.FrameTooShort, default, null);
        }

        // 4. Validate declared payload length without overflow
        ushort payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(decoded[4..6]);
        if (payloadLen > WireConstants.MaxPayloadBytes)
        {
            return new WireParseResult(WireParseStatus.FrameTooLarge, default, null);
        }

        int expectedLen = checked(WireConstants.HeaderBytes + payloadLen + WireConstants.CrcBytes);
        if (decodedLen != expectedLen)
        {
            return new WireParseResult(WireParseStatus.LengthMismatch, default, null);
        }

        // 5. Verify CRC-32C over header + payload
        int bodyLen = WireConstants.HeaderBytes + payloadLen;
        uint expectedCrc = Crc32C.Compute(decoded[..bodyLen]);
        uint actualCrc = BinaryPrimitives.ReadUInt32LittleEndian(decoded[bodyLen..(bodyLen + WireConstants.CrcBytes)]);
        if (actualCrc != expectedCrc)
        {
            return new WireParseResult(WireParseStatus.CrcMismatch, default, null);
        }

        // 6. Validate protocol version
        byte major = decoded[0];
        byte minor = decoded[1];
        if (major != WireConstants.ProtocolMajor || !IsSupportedProtocolMinor(minor) || minor > maxSupportedMinor)
        {
            return new WireParseResult(WireParseStatus.UnsupportedVersion, default, null);
        }

        // 7. Validate header fields & message type
        byte rawType = decoded[2];
        byte flags = decoded[3];
        ushort reserved = BinaryPrimitives.ReadUInt16LittleEndian(decoded[6..8]);
        ulong bootId = BinaryPrimitives.ReadUInt64LittleEndian(decoded[8..16]);
        ulong transportSeq = BinaryPrimitives.ReadUInt64LittleEndian(decoded[16..24]);
        ulong deviceTicks = BinaryPrimitives.ReadUInt64LittleEndian(decoded[24..32]);

        if (flags != 0 || reserved != 0 || bootId == 0 || transportSeq == 0)
        {
            return new WireParseResult(WireParseStatus.InvalidHeader, default, null);
        }

        if (!IsValidMessageType(minor, rawType))
        {
            return new WireParseResult(WireParseStatus.InvalidMessageType, default, null);
        }

        var msgType = (WireMessageType)rawType;
        var header = new WireFrameHeader(major, minor, msgType, flags, payloadLen, reserved, bootId, transportSeq, deviceTicks);
        ReadOnlySpan<byte> payload = decoded.Slice(WireConstants.HeaderBytes, payloadLen);

        // 8. Validate and construct owned message (defensive copy of payload bytes)
        WireMessage? parsed = DecodePayload(minor, msgType, payload);
        if (parsed is null)
        {
            return new WireParseResult(WireParseStatus.InvalidPayload, default, null);
        }

        return new WireParseResult(WireParseStatus.Ok, header, parsed);
    }

    private static bool IsSupportedProtocolMinor(byte minor) =>
        minor == WireConstants.ProtocolMinor || minor == WireConstants.ProtocolMinorV11;

    private static bool IsValidMessageType(byte minor, byte rawType) =>
        minor == WireConstants.ProtocolMinor
            ? rawType is >= (byte)WireMessageType.Hello and <= (byte)WireMessageType.Error
            : rawType is >= (byte)WireMessageType.Hello and <= (byte)WireMessageType.ClockHeartbeat;

    private static bool ValidateHelloFields(HelloMessage hello, byte minor)
    {
        if (hello.TickFrequencyHz == 0 || hello.TickFrequencyHz > MaxSignedInt64 || hello.ResolutionTicks > MaxSignedInt64)
        {
            return false;
        }

        if (minor == WireConstants.ProtocolMinor)
        {
            return (hello.CapabilityFlags & ~WireConstants.CapabilitySynthetic) == 0U &&
                   hello.OriginTag == WireConstants.OriginSynthetic;
        }

        const ushort allowedV11Caps = WireConstants.CapabilitySynthetic | WireConstants.CapabilityPassiveCanListenOnly;
        return (hello.CapabilityFlags & ~allowedV11Caps) == 0U &&
               (hello.OriginTag == WireConstants.OriginSynthetic || hello.OriginTag == WireConstants.OriginPhysical);
    }

    private static bool ValidateCanFields(
        ulong observationSeq,
        ushort busId,
        uint canId,
        CanFrameOptions canOptions,
        byte dlc,
        ImmutableArray<byte> data,
        int wireDataLength)
    {
        if (observationSeq == 0 || observationSeq > MaxSignedInt64 || busId == 0)
        {
            return false;
        }

        const CanFrameOptions allowed = CanFrameOptions.ExtendedId | CanFrameOptions.RemoteTransmissionRequest | CanFrameOptions.ErrorFrame;
        if ((canOptions & ~allowed) != 0)
        {
            return false;
        }

        bool isExtended = canOptions.HasFlag(CanFrameOptions.ExtendedId);
        bool isRtr = canOptions.HasFlag(CanFrameOptions.RemoteTransmissionRequest);
        bool isErr = canOptions.HasFlag(CanFrameOptions.ErrorFrame);
        if (isRtr && isErr)
        {
            return false;
        }

        uint maxId = isExtended ? 0x1FFF_FFFFU : 0x7FFU;
        if (canId > maxId || dlc > WireConstants.MaxCanClassicDataBytes)
        {
            return false;
        }

        if (data.IsDefault)
        {
            return false;
        }

        int expectedDataLength = isRtr ? 0 : dlc;
        return wireDataLength == expectedDataLength && data.Length == wireDataLength;
    }

    private static WireMessage? DecodePayload(byte minor, WireMessageType type, ReadOnlySpan<byte> payload)
    {
        switch (type)
        {
            case WireMessageType.Hello:
            {
                if (payload.Length != WireConstants.HelloPayloadBytes)
                {
                    return null;
                }

                ulong tickFreq = BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]);
                ulong resTicks = BinaryPrimitives.ReadUInt64LittleEndian(payload[8..16]);
                ushort capFlags = BinaryPrimitives.ReadUInt16LittleEndian(payload[16..18]);
                byte originTag = payload[18];
                byte reserved = payload[19];
                if (reserved != 0)
                {
                    return null;
                }

                var hello = new HelloMessage(tickFreq, resTicks, capFlags, originTag);
                return ValidateHelloFields(hello, minor) ? hello : null;
            }

            case WireMessageType.SyntheticObservation:
            {
                if (payload.Length <= WireConstants.SyntheticObservationHeaderBytes ||
                    payload.Length > WireConstants.MaxPayloadBytes)
                {
                    return null;
                }

                ulong obsSeq = BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]);
                ushort channelId = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..10]);
                byte formatTag = payload[10];
                byte obsFlags = payload[11];
                ReadOnlySpan<byte> raw = payload[WireConstants.SyntheticObservationHeaderBytes..];

                if (obsSeq == 0 || channelId == 0 || obsFlags != 0 ||
                    formatTag != WireConstants.FormatSyntheticRawV1 ||
                    raw.Length != WireConstants.SyntheticRawV1Bytes)
                {
                    return null;
                }

                // Defensive immutable copy so subsequent frames cannot mutate emitted payload.
                return new SyntheticObservationMessage(obsSeq, channelId, formatTag, [.. raw]);
            }

            case WireMessageType.DeviceStatus:
            {
                if (payload.Length != WireConstants.DeviceStatusPayloadBytes)
                {
                    return null;
                }

                uint rawState = BinaryPrimitives.ReadUInt32LittleEndian(payload[20..24]);
                uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(payload[24..28]);
                if (rawState is < 1U or > 4U || reserved != 0)
                {
                    return null;
                }

                return new DeviceStatusMessage(
                    BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]),
                    BinaryPrimitives.ReadUInt64LittleEndian(payload[8..16]),
                    BinaryPrimitives.ReadUInt32LittleEndian(payload[16..20]),
                    (WireDeviceState)rawState);
            }

            case WireMessageType.Error:
            {
                if (payload.Length != WireConstants.ErrorPayloadBytes)
                {
                    return null;
                }

                ushort errCode = BinaryPrimitives.ReadUInt16LittleEndian(payload[0..2]);
                ushort detailCode = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..4]);
                uint reserved = BinaryPrimitives.ReadUInt32LittleEndian(payload[4..8]);
                if (errCode == 0 || reserved != 0)
                {
                    return null;
                }

                return new ErrorMessage(errCode, detailCode);
            }

            case WireMessageType.CanFrameObservation:
            {
                if (payload.Length < WireConstants.CanFrameHeaderBytes ||
                    payload.Length > WireConstants.CanFrameHeaderBytes + WireConstants.MaxCanClassicDataBytes)
                {
                    return null;
                }

                ulong obsSeq = BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]);
                ushort busId = BinaryPrimitives.ReadUInt16LittleEndian(payload[8..10]);
                uint canId = BinaryPrimitives.ReadUInt32LittleEndian(payload[10..14]);
                var canOptions = (CanFrameOptions)payload[14];
                byte dlc = payload[15];
                ReadOnlySpan<byte> raw = payload[WireConstants.CanFrameHeaderBytes..];
                ImmutableArray<byte> dataCopy = [.. raw];

                return ValidateCanFields(obsSeq, busId, canId, canOptions, dlc, dataCopy, raw.Length)
                    ? new CanFrameObservationMessage(obsSeq, busId, canId, canOptions, dlc, dataCopy)
                    : null;
            }

            case WireMessageType.ClockHeartbeat:
            {
                if (payload.Length != WireConstants.ClockHeartbeatPayloadBytes)
                {
                    return null;
                }

                return new ClockHeartbeatMessage(
                    BinaryPrimitives.ReadUInt64LittleEndian(payload[0..8]),
                    BinaryPrimitives.ReadUInt64LittleEndian(payload[8..16]),
                    BinaryPrimitives.ReadUInt32LittleEndian(payload[16..20]),
                    BinaryPrimitives.ReadUInt32LittleEndian(payload[20..24]),
                    BinaryPrimitives.ReadUInt32LittleEndian(payload[24..28]),
                    BinaryPrimitives.ReadUInt32LittleEndian(payload[28..32]));
            }

            default:
                return null;
        }
    }
}
