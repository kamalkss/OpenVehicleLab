using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

internal enum CarBroadcastItemKind
{
    /// <summary>One received CAN frame.</summary>
    Frame,

    /// <summary>A line that is not exactly one of the known forms. It may have been a frame.</summary>
    DamagedLine,

    /// <summary>The reader received <see cref="CarBroadcastItem.Count"/> more frames that it could not pass on.</summary>
    ReaderLost,

    /// <summary>The reader's CAN controller restarted and missed an unknown number of frames.</summary>
    ControllerRestart,

    /// <summary><see cref="CarBroadcastItem.Count"/> frames arrived while the app's own queue was full.</summary>
    AppQueueFull,

    /// <summary>The reader stopped passing on frames after <see cref="CarBroadcastItem.Count"/> lines.</summary>
    End,

    /// <summary>The reader sent a different number of frame lines than arrived.</summary>
    CountMismatch,
}

/// <summary>One broadcast line from our car reader, or a loss found while reading them. Holds no reference to the text.</summary>
internal readonly record struct CarBroadcastItem(
    CarBroadcastItemKind Kind, long Milliseconds, uint CanId = 0, bool IsExtended = false, byte Length = 0, ulong Data = 0, long Count = 0)
{
    public ImmutableArray<byte> DataBytes()
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, Data);
        return [.. bytes[..Length]];
    }

    /// <summary>
    /// Reads one line without its line end, in the exact form that car_reader.hpp describes. Anything else is refused:
    /// a guessed frame would be worse than a recorded loss.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> line, out CarBroadcastItem item)
    {
        item = default;
        if (!line.StartsWith("B ", StringComparison.Ordinal))
        {
            return false;
        }

        Span<Range> ranges = stackalloc Range[7];
        int count = line.Split(ranges, ' ');
        if (count is < 3 or > 6 || !TryDecimal(line[ranges[1]], out long milliseconds))
        {
            return false;
        }

        ReadOnlySpan<char> kind = line[ranges[2]];
        if (kind is "GAP" && count == 3)
        {
            item = new CarBroadcastItem(CarBroadcastItemKind.ControllerRestart, milliseconds);
            return true;
        }

        if (kind is "LOST" or "END")
        {
            if (count != 4 || !TryDecimal(line[ranges[3]], out long total))
            {
                return false;
            }

            item = new CarBroadcastItem(kind is "END" ? CarBroadcastItemKind.End : CarBroadcastItemKind.ReaderLost, milliseconds, Count: total);
            return true;
        }

        bool extended = kind is "E";
        if ((!extended && kind is not "S") || count < 5)
        {
            return false;
        }

        ReadOnlySpan<char> id = line[ranges[3]];
        ReadOnlySpan<char> size = line[ranges[4]];
        if (id.Length != (extended ? 8 : 3) || !TryHex(id, out ulong canId) || canId > (extended ? 0x1FFF_FFFFUL : 0x7FFUL)
            || size is not [>= '0' and <= '8'])
        {
            return false;
        }

        int length = size[0] - '0';
        ulong data = 0;
        if (length == 0 ? count != 5 : count != 6 || line[ranges[5]].Length != length * 2 || !TryHex(line[ranges[5]], out data))
        {
            return false;
        }

        item = new CarBroadcastItem(
            CarBroadcastItemKind.Frame, milliseconds, (uint)canId, extended, (byte)length, length == 0 ? 0 : data << (64 - (8 * length)));
        return true;
    }

    private static bool TryDecimal(ReadOnlySpan<char> text, out long value)
    {
        value = 0;
        if (text.IsEmpty || text.Length > 18)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    private static bool TryHex(ReadOnlySpan<char> text, out ulong value)
    {
        value = 0;
        foreach (char c in text)
        {
            if (!char.IsAsciiHexDigitUpper(c))
            {
                return false;
            }

            value = (value << 4) | (uint)(c <= '9' ? c - '0' : c - 'A' + 10);
        }

        return true;
    }
}
