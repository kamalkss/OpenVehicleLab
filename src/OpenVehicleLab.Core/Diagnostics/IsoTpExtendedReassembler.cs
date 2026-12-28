using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <param name="Module">The CAN address and the module's own byte, such as 758:2A.</param>
public sealed record ExtendedIsoTpReply(string Module, ImmutableArray<byte> Payload, string? Error);

/// <summary>
/// Puts together ISO 15765-2 replies whose first data byte names the module, as behind Toyota's 0x750 gateway. The
/// lines are as an ELM327 with headers on prints them: the CAN address, then the bytes.
/// </summary>
public static class IsoTpExtendedReassembler
{
    public const int MaxLines = 1024;

    public static IReadOnlyList<ExtendedIsoTpReply> Reassemble(IEnumerable<string> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var modules = new List<string>();
        var frames = new Dictionary<string, List<(byte[] Bytes, string RawLine)>>(StringComparer.Ordinal);
        foreach (string line in lines.Take(MaxLines))
        {
            string[] tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 3 || tokens[0].Length != 3
                || !tokens.Skip(1).All(static t => t.Length == 2 && byte.TryParse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _)))
            {
                continue;
            }

            string module = $"{tokens[0].ToUpperInvariant()}:{tokens[1].ToUpperInvariant()}";
            if (!frames.TryGetValue(module, out List<(byte[] Bytes, string RawLine)>? own))
            {
                frames[module] = own = [];
                modules.Add(module);
            }

            own.Add(([.. tokens.Skip(2).Select(static t => byte.Parse(t, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture))], line));
        }

        return
        [
            .. modules.Select(module =>
            {
                List<(byte[] Bytes, string RawLine)> own = frames[module];
                byte[] first = own[0].Bytes;
                bool single = own.Count == 1 && first[0] is >= 1 and <= 6 && first[0] < first.Length;
                if (single)
                {
                    return new ExtendedIsoTpReply(module, [.. first.AsSpan(1, first[0])], null);
                }

                return own.Count > 1 && ElmResponseParser.TryAssembleEcuPayload(own, true, out ImmutableArray<byte> payload, out _, out string? error, shortest: 7)
                    ? new ExtendedIsoTpReply(module, payload, null)
                    : new ExtendedIsoTpReply(module, [], "The reply is cut off or out of order.");
            }),
        ];
    }
}
