using System.Buffers.Binary;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Simulation;

/// <summary>
/// Internal synthetic 8-byte little-endian binary payload (ovl.synthetic.raw.v1).
/// Not an OBD-II PID or OEM protocol format.
/// </summary>
public readonly record struct SyntheticRawPayloadV1
{
    public const string FormatId = "ovl.synthetic.raw.v1";
    public const int ByteLength = 8;
    public const ushort SignalTagEngineSpeed = 1;
    public const ushort SignalTagCoolant = 2;
    public const byte FlagNone = 0x00;
    public const byte FlagValidZero = 0x01;
    private const byte AllowedFlagsMask = 0x01;

    public SyntheticRawPayloadV1(ushort signalTag, ushort rawValue, byte flags = FlagNone)
    {
        if (signalTag is not (SignalTagEngineSpeed or SignalTagCoolant))
        {
            throw new ArgumentOutOfRangeException(
                nameof(signalTag),
                signalTag,
                $"Unknown synthetic signal tag '{signalTag}'. Allowed tags: 1 (engine speed), 2 (coolant)."
            );
        }

        if ((flags & ~AllowedFlagsMask) != 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(flags),
                flags,
                $"Reserved flag bits must be zero (received 0x{flags:X2})."
            );
        }

        SignalTag = signalTag;
        RawValue = rawValue;
        Flags = flags;
        IsInitialized = true;
    }

    public ushort SignalTag { get; }
    public ushort RawValue { get; }
    public byte Flags { get; }
    public bool IsInitialized { get; }

    public OwnedBytes Encode()
    {
        if (!IsInitialized)
        {
            throw new InvalidOperationException(
                "Cannot encode an uninitialized SyntheticRawPayloadV1."
            );
        }

        Span<byte> buffer = stackalloc byte[ByteLength];
        buffer.Clear();
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[..2], SignalTag);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer[2..4], RawValue);
        buffer[4] = Flags;
        // Bytes 5..7 remain 0x00 reserved.
        return OwnedBytes.CopyFrom(FormatId, buffer, ByteLength);
    }

    public static SyntheticRawPayloadV1 Decode(OwnedBytes owned)
    {
        ArgumentNullException.ThrowIfNull(owned);
        if (!string.Equals(owned.FormatId, FormatId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Expected format '{FormatId}', received '{owned.FormatId}'.",
                nameof(owned)
            );
        }

        ReadOnlySpan<byte> bytes = owned.AsSpan();
        if (bytes.Length != ByteLength)
        {
            throw new ArgumentException(
                $"Payload length must be exactly {ByteLength} bytes, received {bytes.Length}.",
                nameof(owned)
            );
        }

        if (bytes[5] != 0 || bytes[6] != 0 || bytes[7] != 0)
        {
            throw new ArgumentException(
                "Reserved trailing bytes (offsets 5..7) must be zero.",
                nameof(owned)
            );
        }

        ushort tag = BinaryPrimitives.ReadUInt16LittleEndian(bytes[..2]);
        ushort rawValue = BinaryPrimitives.ReadUInt16LittleEndian(bytes[2..4]);
        byte flags = bytes[4];
        return new SyntheticRawPayloadV1(tag, rawValue, flags);
    }
}
