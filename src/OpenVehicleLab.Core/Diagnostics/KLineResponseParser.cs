using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Reads the K-line lines an ELM327 prints with headers on (ISO 9141-2 and ISO 14230-4): three header bytes, the data and
/// a one-byte additive checksum. A line that does not add up is refused and none of its bytes are used.
/// </summary>
public static class KLineResponseParser
{
    /// <summary>Starts the name of a K-line module, so that a saved record says how its bytes are laid out.</summary>
    public const string SourcePrefix = "KLINE:";

    public static bool IsKLineSource(string? sourceEcu) =>
        sourceEcu?.StartsWith(SourcePrefix, StringComparison.OrdinalIgnoreCase) == true;

    public static bool TryParseLine(string line, out string sourceEcu, out byte[] payload, out string? error)
    {
        ArgumentNullException.ThrowIfNull(line);
        sourceEcu = string.Empty;
        payload = [];
        string[] tokens = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

        // Three header bytes, at least one byte of data and the checksum.
        if (tokens.Length < 5)
        {
            error = $"'{line}' is too short for a K-line message.";
            return false;
        }

        var bytes = new byte[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Length != 2 || !byte.TryParse(tokens[i], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out bytes[i]))
            {
                error = $"'{line}' is not a K-line message with headers on.";
                return false;
            }
        }

        // ISO 9141-2 answers "48 6B module"; ISO 14230-4 answers "80+length F1 module".
        bool iso9141 = bytes[0] == 0x48 && bytes[1] == 0x6B;
        bool kwp = (bytes[0] & 0xC0) == 0x80 && bytes[1] == 0xF1;
        if (!iso9141 && !kwp)
        {
            error = $"'{line}' does not start with a K-line reply header.";
            return false;
        }

        if ((byte)bytes[..^1].Sum(static b => b) != bytes[^1])
        {
            error = $"The checksum of the K-line message '{line}' is wrong.";
            return false;
        }

        if (kwp && (bytes[0] & 0x3F) != bytes.Length - 4)
        {
            error = $"The K-line message '{line}' does not hold the number of bytes its header says.";
            return false;
        }

        sourceEcu = SourcePrefix + tokens[2].ToUpperInvariant();
        payload = bytes[3..^1];
        error = null;
        return true;
    }

    /// <summary>
    /// Joins the messages of one module. A list of fault codes repeats its first byte in each message, and module
    /// identity (service 09) numbers its messages; every other reply is one message.
    /// </summary>
    public static bool TryAssemble(IReadOnlyList<byte[]> messages, out ImmutableArray<byte> payload, out string? error)
    {
        ArgumentNullException.ThrowIfNull(messages);
        payload = [];
        error = null;
        byte[] first = messages[0];
        if (first[0] is 0x43 or 0x47 or 0x4A)
        {
            if (messages.Any(m => m[0] != first[0] || m.Length % 2 == 0))
            {
                error = "The K-line messages of one fault code list do not belong together.";
                return false;
            }

            payload = [first[0], .. messages.SelectMany(static m => m.Skip(1))];
            return true;
        }

        if (first[0] == 0x49)
        {
            for (int i = 0; i < messages.Count; i++)
            {
                byte[] m = messages[i];
                if (m.Length < 4 || m[0] != 0x49 || m[1] != first[1] || m[2] != i + 1)
                {
                    error = "A numbered K-line message is missing or out of order.";
                    return false;
                }
            }

            payload = [0x49, first[1], .. messages.SelectMany(static m => m.Skip(3))];
            return true;
        }

        if (messages.Count > 1)
        {
            error = "One module answered the same K-line question more than once.";
            return false;
        }

        payload = [.. first];
        return true;
    }
}
