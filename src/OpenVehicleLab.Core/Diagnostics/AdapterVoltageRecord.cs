using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// The answer to <c>ATRV</c>: the supply voltage a commercial adapter measures at the socket. The car is not asked.
/// Saved as the adapter wrote it, as evidence of its own kind, so it is never taken for a module's reply.
/// </summary>
public static class AdapterVoltageRecord
{
    public const string FormatId = "ovl.adapter.voltage.v1";
    public const string Channel = "adapter/voltage";
    private const int MaxReplyChars = 64;

    // Outside this a 12 V car's socket cannot be; such an answer is a fault of the adapter.
    private const decimal Lowest = 5m;
    private const decimal Highest = 20m;

    public static OwnedBytes Encode(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string kept = reply.Length > MaxReplyChars ? reply[..MaxReplyChars] : reply;
        return OwnedBytes.CopyFrom(FormatId, Encoding.UTF8.GetBytes(kept));
    }

    public static bool TryDecode(ReadOnlySpan<byte> stored, out FixedPointValue volts) =>
        TryParse(Encoding.UTF8.GetString(stored), out volts);

    /// <summary>
    /// "12.4V" on its own line, with or without the echo of the command. Adapters also write "12.4 V" or "12.4v".
    /// Anything else is no voltage.
    /// </summary>
    public static bool TryParse(string reply, out FixedPointValue volts)
    {
        ArgumentNullException.ThrowIfNull(reply);
        volts = default;
        string[] lines = [.. reply.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(static l => l.Trim(' ', '>', '\0'))
            .Where(static l => l.Length > 0 && !l.Equals("ATRV", StringComparison.OrdinalIgnoreCase))];
        if (lines is not [var line] || line[^1] is not ('V' or 'v')
            || !decimal.TryParse(line[..^1].TrimEnd(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            || value < Lowest || value > Highest || value.Scale > 2)
        {
            return false;
        }

        int places = value.Scale;
        volts = new FixedPointValue((long)(value * (places == 0 ? 1 : places == 1 ? 10 : 100)), (sbyte)-places);
        return true;
    }
}
