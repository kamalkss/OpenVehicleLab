using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Takes one signal out of the data bytes of a frame, in either byte order.</summary>
public static class DbcBitExtractor
{
    /// <summary>
    /// Reads the number stored in <paramref name="data"/>, which must hold the whole signal.
    /// The result can hold every signed and unsigned 64-bit number exactly.
    /// </summary>
    public static Int128 ExtractRaw(ReadOnlySpan<byte> data, DbcSignal signal)
    {
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(data.Length, CanFdRawEnvelopeV1.MaxDataLength);
        int end = EndPosition(signal.ByteOrder, signal.StartBit, signal.BitLength);
        if (end > data.Length * 8)
        {
            throw new ArgumentException($"The signal '{signal.Name}' needs {end} bits but only {data.Length * 8} are there.", nameof(data));
        }

        ulong raw = 0;
        for (int i = 0; i < signal.BitLength; i++)
        {
            int position = BitPosition(signal.ByteOrder, signal.StartBit, i);
            ulong bit = (ulong)(data[position / 8] >> (position % 8)) & 1;
            raw = signal.ByteOrder == VehicleSignalByteOrder.LittleEndian ? raw | (bit << i) : (raw << 1) | bit;
        }

        // Moving the signal to the top and back again extends the sign when there is one.
        int unused = 64 - signal.BitLength;
        return signal.IsSigned ? (long)(raw << unused) >> unused : (Int128)raw;
    }

    /// <summary>Reads a signal from a frame. A frame that does not fit the definition gives no value, never zero.</summary>
    public static DbcSignalReading Read(CanRawEnvelopeV1 frame, DbcMessage message, DbcSignal signal)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signal);
        return Read(Fits(frame, message), frame.Data.AsSpan(), message, signal);
    }

    /// <inheritdoc cref="Read(CanRawEnvelopeV1, DbcMessage, DbcSignal)"/>
    public static DbcSignalReading Read(CanFdRawEnvelopeV1 frame, DbcMessage message, DbcSignal signal)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signal);
        return Read(Fits(frame, message), frame.Data.AsSpan(), message, signal);
    }

    /// <summary>
    /// Whether a frame carries this signal. A paged signal is present only when the switch of a fitting frame holds its
    /// number, so for a frame that does not fit nothing can be said and it is not present.
    /// </summary>
    public static bool IsPresent(CanRawEnvelopeV1 frame, DbcMessage message, DbcSignal signal)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return IsPresent(Fits(frame, message), frame.Data.AsSpan(), message, signal);
    }

    internal static bool IsPresent(bool fits, ReadOnlySpan<byte> data, DbcMessage message, DbcSignal signal)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(signal);
        if (signal.MultiplexValue is not { } page)
        {
            return true;
        }

        DbcSignal? selector = message.Signals.FirstOrDefault(static s => s.IsMultiplexor);
        return fits && selector is not null && ExtractRaw(data, selector) == page;
    }

    internal static DbcSignalReading Read(bool fits, ReadOnlySpan<byte> data, DbcMessage message, DbcSignal signal)
    {
        if (!fits || !IsPresent(fits, data, message, signal))
        {
            return new DbcSignalReading(SampleValidity.Invalid, null, null, null, false);
        }

        Int128 raw = ExtractRaw(data, signal);
        string? label = signal.ValueLabels.GetValueOrDefault(raw);
        try
        {
            decimal value = ((decimal)raw * signal.Scale) + signal.Offset;
            bool outside = signal.HasDeclaredRange && (value < signal.Minimum || value > signal.Maximum);
            return new DbcSignalReading(SampleValidity.Valid, raw, value, label, outside);
        }
        catch (OverflowException)
        {
            return new DbcSignalReading(SampleValidity.Error, raw, null, label, false);
        }
    }

    internal static bool Fits(CanRawEnvelopeV1 frame, DbcMessage message) =>
        !frame.IsRemoteRequest
        && !frame.IsErrorFrame
        && frame.IsExtended == message.IsExtended
        && frame.CanId == message.CanId
        && frame.Data.Length >= message.Dlc;

    internal static bool Fits(CanFdRawEnvelopeV1 frame, DbcMessage message) =>
        !frame.IsErrorFrame
        && frame.IsExtended == message.IsExtended
        && frame.CanId == message.CanId
        && frame.Data.Length >= message.Dlc;

    /// <summary>
    /// Number of data bits up to and including the last one the signal uses, counted in the direction the signal runs.
    /// Motorola bits run 7..0, 15..8 and so on, so bit 7 is the first one on the wire.
    /// </summary>
    internal static int EndPosition(VehicleSignalByteOrder order, int startBit, int bitLength) =>
        bitLength + (order == VehicleSignalByteOrder.LittleEndian ? startBit : MotorolaPosition(startBit));

    /// <summary>Where the <paramref name="index"/>th bit of a signal is, as byte times 8 plus the bit number in that byte.</summary>
    internal static int BitPosition(VehicleSignalByteOrder order, int startBit, int index)
    {
        if (order == VehicleSignalByteOrder.LittleEndian)
        {
            return startBit + index;
        }

        // The same turn of the bit number within its byte, forwards and back.
        return MotorolaPosition(MotorolaPosition(startBit) + index);
    }

    private static int MotorolaPosition(int bit) => (bit / 8 * 8) + 7 - (bit % 8);
}
