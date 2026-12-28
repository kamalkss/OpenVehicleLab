using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Immutable raw classic CAN observation payload stored inside <see cref="OwnedBytes"/> (<c>ovl.can.raw.v1</c>).
/// Preserves raw CAN frame identifier, flags, DLC, and exact frame data bytes without mutating or decoding them.
/// </summary>
public sealed record CanRawEnvelopeV1
{
    public const string FormatId = "ovl.can.raw.v1";
    public const byte CurrentVersion = 1;
    public const int MaxClassicDataLength = 8;

    private const int HeaderSize = 18;
    private static readonly byte[] MagicBytes = "OVLCAN1\0"u8.ToArray();

    public CanRawEnvelopeV1(
        ushort busId,
        uint canId,
        bool isExtended,
        bool isRemoteRequest,
        bool isErrorFrame,
        byte dlc,
        ImmutableArray<byte> data)
    {
        if (busId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(busId), busId, "BusId must be at least 1.");
        }

        if (isRemoteRequest && isErrorFrame)
        {
            throw new ArgumentException("A CAN frame cannot be both a remote request and an error frame.", nameof(isErrorFrame));
        }

        uint maxId = isExtended ? 0x1FFF_FFFFU : 0x7FFU;
        if (canId > maxId)
        {
            throw new ArgumentOutOfRangeException(nameof(canId), canId, $"CAN ID 0x{canId:X} exceeds valid {(isExtended ? "29-bit" : "11-bit")} range.");
        }

        if (dlc > MaxClassicDataLength)
        {
            throw new ArgumentOutOfRangeException(nameof(dlc), dlc, $"Classic CAN DLC must be between 0 and {MaxClassicDataLength}.");
        }

        if (data.IsDefault)
        {
            throw new ArgumentException("Data array must not be default.", nameof(data));
        }

        int expectedDataLength = isRemoteRequest ? 0 : dlc;
        if (data.Length != expectedDataLength)
        {
            throw new ArgumentException($"CAN payload length {data.Length} does not match expected length {expectedDataLength} for DLC={dlc} and RTR={isRemoteRequest}.", nameof(data));
        }

        BusId = busId;
        CanId = canId;
        IsExtended = isExtended;
        IsRemoteRequest = isRemoteRequest;
        IsErrorFrame = isErrorFrame;
        Dlc = dlc;
        Data = data;
    }

    public ushort BusId { get; }
    public uint CanId { get; }
    public bool IsExtended { get; }
    public bool IsRemoteRequest { get; }
    public bool IsErrorFrame { get; }
    public byte Dlc { get; }
    public ImmutableArray<byte> Data { get; }

    public OwnedBytes Encode()
    {
        byte flags = 0;
        if (IsExtended) flags |= 0x01;
        if (IsRemoteRequest) flags |= 0x02;
        if (IsErrorFrame) flags |= 0x04;

        byte[] buffer = new byte[HeaderSize + Data.Length];
        MagicBytes.CopyTo(buffer, 0);
        buffer[8] = CurrentVersion;
        buffer[9] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), BusId);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), CanId);
        buffer[16] = Dlc;
        buffer[17] = (byte)Data.Length;
        if (Data.Length > 0)
        {
            Data.AsSpan().CopyTo(buffer.AsSpan(HeaderSize));
        }

        return OwnedBytes.CopyFrom(FormatId, buffer);
    }

    public static CanRawEnvelopeV1 Decode(OwnedBytes owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        if (!string.Equals(owned.FormatId, FormatId, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unexpected raw payload format '{owned.FormatId}'; expected '{FormatId}'.");
        }

        ReadOnlySpan<byte> bytes = owned.AsSpan();
        if (bytes.Length < HeaderSize || bytes.Length > HeaderSize + MaxClassicDataLength)
        {
            throw new InvalidDataException($"Invalid '{FormatId}' byte length {bytes.Length}.");
        }

        if (!bytes[..8].SequenceEqual(MagicBytes))
        {
            throw new InvalidDataException($"Invalid '{FormatId}' magic header.");
        }

        byte version = bytes[8];
        if (version != CurrentVersion)
        {
            throw new InvalidDataException($"Unsupported '{FormatId}' version {version}.");
        }

        byte flags = bytes[9];
        if ((flags & ~0x07) != 0)
        {
            throw new InvalidDataException($"Unsupported '{FormatId}' flags 0x{flags:X2}.");
        }

        ushort busId = BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(10, 2));
        uint canId = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12, 4));
        byte dlc = bytes[16];
        byte dataLength = bytes[17];
        if (bytes.Length != HeaderSize + dataLength)
        {
            throw new InvalidDataException($"Declared '{FormatId}' data length {dataLength} does not match envelope length {bytes.Length}.");
        }

        bool isExtended = (flags & 0x01) != 0;
        bool isRemoteRequest = (flags & 0x02) != 0;
        bool isErrorFrame = (flags & 0x04) != 0;

        try
        {
            return new CanRawEnvelopeV1(
                busId,
                canId,
                isExtended,
                isRemoteRequest,
                isErrorFrame,
                dlc,
                [.. bytes.Slice(HeaderSize, dataLength)]);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"Invalid '{FormatId}' envelope fields: {ex.Message}", ex);
        }
    }
}
