using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One raw CAN FD or classic CAN frame as <c>ovl.canfd.raw.v1</c>. The bytes are kept exactly and never decoded here.
/// <c>ovl.can.raw.v1</c> (<see cref="CanRawEnvelopeV1"/>) is unchanged and stays the format for classic recordings.
/// </summary>
public sealed record CanFdRawEnvelopeV1
{
    public const string FormatId = "ovl.canfd.raw.v1";
    public const byte CurrentVersion = 1;
    public const int MaxDataLength = 64;

    private const int HeaderSize = 17;
    private const byte ExtendedFlag = 0x01;
    private const byte FdFlag = 0x02;
    private const byte BitRateSwitchFlag = 0x04;
    private const byte ErrorStateFlag = 0x08;
    private const byte ErrorFrameFlag = 0x10;
    private const byte KnownFlags = 0x1F;
    private static readonly byte[] MagicBytes = "OVLCFD1\0"u8.ToArray();

    public CanFdRawEnvelopeV1(
        ushort busId,
        uint canId,
        bool isExtended,
        bool isFdFrame,
        bool bitRateSwitch,
        bool errorStateIndicator,
        bool isErrorFrame,
        ImmutableArray<byte> data)
    {
        if (busId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(busId), busId, "BusId must be at least 1.");
        }

        if (canId > (isExtended ? 0x1FFF_FFFFU : 0x7FFU))
        {
            throw new ArgumentOutOfRangeException(nameof(canId), canId, $"CAN ID 0x{canId:X} exceeds the {(isExtended ? "29-bit" : "11-bit")} range.");
        }

        if (!isFdFrame && (bitRateSwitch || errorStateIndicator))
        {
            throw new ArgumentException("Only a CAN FD frame has a bit rate switch or an error state indicator.", nameof(isFdFrame));
        }

        if (data.IsDefault)
        {
            throw new ArgumentException("Data array must not be default.", nameof(data));
        }

        if (!IsValidLength(data.Length) || (!isFdFrame && data.Length > CanRawEnvelopeV1.MaxClassicDataLength))
        {
            throw new ArgumentException($"A {(isFdFrame ? "CAN FD" : "classic CAN")} frame cannot carry {data.Length} bytes.", nameof(data));
        }

        BusId = busId;
        CanId = canId;
        IsExtended = isExtended;
        IsFdFrame = isFdFrame;
        BitRateSwitch = bitRateSwitch;
        ErrorStateIndicator = errorStateIndicator;
        IsErrorFrame = isErrorFrame;
        Data = data;
    }

    public ushort BusId { get; }
    public uint CanId { get; }
    public bool IsExtended { get; }
    public bool IsFdFrame { get; }
    public bool BitRateSwitch { get; }
    public bool ErrorStateIndicator { get; }
    public bool IsErrorFrame { get; }
    public ImmutableArray<byte> Data { get; }

    /// <summary>The data lengths a CAN FD frame can have: 0 to 8, then 12, 16, 20, 24, 32, 48 and 64.</summary>
    public static bool IsValidLength(int length) => length is (>= 0 and <= 8) or 12 or 16 or 20 or 24 or 32 or 48 or 64;

    public OwnedBytes Encode()
    {
        byte[] buffer = new byte[HeaderSize + Data.Length];
        MagicBytes.CopyTo(buffer, 0);
        buffer[8] = CurrentVersion;
        buffer[9] = (byte)((IsExtended ? ExtendedFlag : 0) | (IsFdFrame ? FdFlag : 0) | (BitRateSwitch ? BitRateSwitchFlag : 0)
            | (ErrorStateIndicator ? ErrorStateFlag : 0) | (IsErrorFrame ? ErrorFrameFlag : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(10, 2), BusId);
        BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(12, 4), CanId);
        buffer[16] = (byte)Data.Length;
        Data.AsSpan().CopyTo(buffer.AsSpan(HeaderSize));
        return OwnedBytes.CopyFrom(FormatId, buffer);
    }

    public static CanFdRawEnvelopeV1 Decode(OwnedBytes owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        if (!string.Equals(owned.FormatId, FormatId, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"Unexpected raw payload format '{owned.FormatId}'; expected '{FormatId}'.");
        }

        ReadOnlySpan<byte> bytes = owned.AsSpan();
        if (bytes.Length < HeaderSize || bytes.Length > HeaderSize + MaxDataLength || !bytes[..8].SequenceEqual(MagicBytes))
        {
            throw new InvalidDataException($"Not an '{FormatId}' envelope.");
        }

        byte flags = bytes[9];
        if (bytes[8] != CurrentVersion || (flags & ~KnownFlags) != 0)
        {
            throw new InvalidDataException($"Unsupported '{FormatId}' version {bytes[8]} or flags 0x{flags:X2}.");
        }

        if (bytes.Length != HeaderSize + bytes[16])
        {
            throw new InvalidDataException($"The declared '{FormatId}' data length does not match the envelope length.");
        }

        try
        {
            return new CanFdRawEnvelopeV1(
                BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(10, 2)),
                BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(12, 4)),
                (flags & ExtendedFlag) != 0,
                (flags & FdFlag) != 0,
                (flags & BitRateSwitchFlag) != 0,
                (flags & ErrorStateFlag) != 0,
                (flags & ErrorFrameFlag) != 0,
                ImmutableArray.Create(bytes[HeaderSize..]));
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException($"Invalid '{FormatId}' envelope fields: {ex.Message}", ex);
        }
    }
}
