using System.Buffers.Binary;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Declarative definition for a read-only maker-specific signal: a UDS data identifier (0x22) or a local identifier (0x21).
/// Supports bounded integer/bitfield extraction and checked linear scaling (raw * Scale + Offset) without dynamic scripts.
/// </summary>
public sealed record VehicleSignalDefinition(
    string SignalId,
    string DisplayName,
    string VehicleSystem,
    byte ServiceId,
    ushort DataIdentifier,
    int ExpectedMinPayloadBytes,
    int ByteOffset,
    int ByteLength,
    int? BitOffset,
    int? BitLength,
    bool IsSigned,
    VehicleSignalByteOrder ByteOrder,
    decimal Scale,
    decimal Offset,
    string Unit,
    string SourceReference,
    VehicleDefinitionVerificationStatus VerificationStatus,
    ImmutableArray<VehicleSignalExample> ExpectedExamples)
{
    /// <summary>
    /// How far the meaning has been checked: 0 reported, 1 reviewed, 2 observed, 3 cross-checked. Level 0 shows no value,
    /// and anything below 3 is marked unconfirmed. Required for a 0x21 signal.
    /// </summary>
    public int? Level { get; init; }

    /// <summary>What supports the meaning. Some states never allow level 2 or higher.</summary>
    public SignalVerificationState? VerificationState { get; init; }

    /// <summary>1 to 9, how direct the source is, as the definition's author ranks it.</summary>
    public int? SourceTier { get; init; }

    /// <summary>The licence of this signal's source, when it differs from the pack's.</summary>
    public string? LicenseNotice { get; init; }

    /// <summary>The standard reading this signal was compared with.</summary>
    public string? DualAnchorReferenceSignal { get; init; }

    /// <summary>
    /// The exact number of data bytes the identifier, or the extended record, carries. A reply holding several can be
    /// split only when this is given.
    /// </summary>
    public int? DataLength { get; init; }

    /// <summary>Where the module is asked, such as 7E0, 750 or 18DA10F1. Without it the signal fits any module.</summary>
    public string? TxCanId { get; init; }

    public string? RxCanId { get; init; }

    /// <summary>The module's own byte behind the 0x750 gateway.</summary>
    public byte? ExtendedAddress { get; init; }

    /// <summary>The app's own byte in a 29-bit address. F1 unless the definition says E0.</summary>
    public byte? TesterAddress { get; init; }

    public EnhancedTarget? Target => TxCanId is null || RxCanId is null ? null : new EnhancedTarget(TxCanId, RxCanId, ExtendedAddress);

    /// <summary>The name replies of this signal's module are saved under, or null for any module.</summary>
    public string? Module => Target?.Module;

    public bool IsFrom(string? sourceEcu) => Module is null || string.Equals(Module, sourceEcu, StringComparison.OrdinalIgnoreCase);

    public bool TryDecodeDataBytes(
        ReadOnlySpan<byte> dataBytes,
        out FixedPointValue? fixedPoint,
        out decimal? decimalValue,
        out string? error)
    {
        fixedPoint = null;
        decimalValue = null;

        if (ByteLength is not (1 or 2 or 4))
        {
            error = $"Unsupported byte length {ByteLength} on signal '{SignalId}'; expected 1, 2, or 4.";
            return false;
        }

        if (ByteOffset < 0 || ExpectedMinPayloadBytes < ByteOffset + ByteLength)
        {
            error = $"Invalid field layout (offset={ByteOffset}, len={ByteLength}) for declared payload length {ExpectedMinPayloadBytes}.";
            return false;
        }

        if (dataBytes.Length < ExpectedMinPayloadBytes || dataBytes.Length < ByteOffset + ByteLength)
        {
            error = $"Payload too short ({dataBytes.Length} byte(s)); expected at least {Math.Max(ExpectedMinPayloadBytes, ByteOffset + ByteLength)} data byte(s) for '{SignalId}'.";
            return false;
        }

        ReadOnlySpan<byte> slice = dataBytes.Slice(ByteOffset, ByteLength);
        ulong rawUnsigned = (ByteLength, ByteOrder) switch
        {
            (1, _) => slice[0],
            (2, VehicleSignalByteOrder.BigEndian) => BinaryPrimitives.ReadUInt16BigEndian(slice),
            (2, VehicleSignalByteOrder.LittleEndian) => BinaryPrimitives.ReadUInt16LittleEndian(slice),
            (4, VehicleSignalByteOrder.BigEndian) => BinaryPrimitives.ReadUInt32BigEndian(slice),
            (4, VehicleSignalByteOrder.LittleEndian) => BinaryPrimitives.ReadUInt32LittleEndian(slice),
            _ => 0UL,
        };

        long rawSignedOrUnsigned;
        int bitWidth = ByteLength * 8;
        if (BitOffset.HasValue || BitLength.HasValue)
        {
            if (!BitOffset.HasValue || !BitLength.HasValue || BitOffset.Value < 0 || BitLength.Value <= 0 || BitOffset.Value + BitLength.Value > bitWidth)
            {
                error = $"Invalid bitfield specification (bitOffset={BitOffset}, bitLength={BitLength}) for {bitWidth}-bit word on '{SignalId}'.";
                return false;
            }

            bitWidth = BitLength.Value;
            ulong mask = bitWidth == 64 ? ulong.MaxValue : ((1UL << bitWidth) - 1UL);
            rawUnsigned = (rawUnsigned >> BitOffset.Value) & mask;
        }

        if (IsSigned)
        {
            if (bitWidth < 2)
            {
                error = $"Signed signal '{SignalId}' requires at least 2 bits.";
                return false;
            }

            ulong signBit = 1UL << (bitWidth - 1);
            if ((rawUnsigned & signBit) != 0)
            {
                ulong extendMask = bitWidth >= 64 ? ulong.MaxValue : ((1UL << bitWidth) - 1UL);
                long negative = unchecked((long)(rawUnsigned | ~extendMask));
                rawSignedOrUnsigned = negative;
            }
            else
            {
                rawSignedOrUnsigned = checked((long)rawUnsigned);
            }
        }
        else
        {
            rawSignedOrUnsigned = checked((long)rawUnsigned);
        }

        decimal computed;
        try
        {
            computed = checked(((decimal)rawSignedOrUnsigned * Scale) + Offset);
        }
        catch (OverflowException)
        {
            error = $"Numeric overflow scaling raw value {rawSignedOrUnsigned} for signal '{SignalId}'.";
            return false;
        }

        if (!TryConvertDecimalToFixedPoint(computed, out FixedPointValue converted, out error))
        {
            return false;
        }

        fixedPoint = converted;
        decimalValue = computed;
        return true;
    }

    internal static bool TryConvertDecimalToFixedPoint(decimal value, out FixedPointValue fixedPoint, out string? error)
    {
        int[] bits = decimal.GetBits(value);
        byte scale = (byte)((bits[3] >> 16) & 0x7F);
        bool isNegative = (bits[3] & unchecked((int)0x8000_0000)) != 0;

        if (bits[2] != 0 || scale > EvidenceLimits.MaxScaleExponent)
        {
            fixedPoint = default;
            error = $"Scaled value '{value}' exceeds FixedPointValue precision/exponent bounds (scale={scale}).";
            return false;
        }

        ulong absMantissa = ((ulong)(uint)bits[1] << 32) | (uint)bits[0];
        if (!isNegative)
        {
            if (absMantissa > long.MaxValue)
            {
                fixedPoint = default;
                error = $"Scaled value '{value}' exceeds signed 64-bit mantissa.";
                return false;
            }

            fixedPoint = new FixedPointValue((long)absMantissa, (sbyte)(-scale));
            error = null;
            return true;
        }

        if (absMantissa == 9223372036854775808UL)
        {
            fixedPoint = new FixedPointValue(long.MinValue, (sbyte)(-scale));
            error = null;
            return true;
        }

        if (absMantissa > long.MaxValue)
        {
            fixedPoint = default;
            error = $"Scaled negative value '{value}' exceeds signed 64-bit mantissa.";
            return false;
        }

        fixedPoint = new FixedPointValue(-(long)absMantissa, (sbyte)(-scale));
        error = null;
        return true;
    }
}
