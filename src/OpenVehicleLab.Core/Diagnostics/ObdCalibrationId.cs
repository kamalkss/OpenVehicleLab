using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// One item of module identity (Service 09): software calibration identifier (part 04), calibration verification
/// number (06) or module name (0A). It names the module's software, not the vehicle. The VIN (part 02) is never
/// requested. Lengths agree between Wikipedia "OBD-II PIDs" and python-OBD.
/// </summary>
public sealed record ObdCalibrationId(
    string? SourceEcu, string Value, DiagnosticEvidenceReference? EvidenceReference = null, byte Part = 0x04)
{
    public static bool TryParseResponse(
        ReadOnlySpan<byte> rawResponse,
        string? sourceEcu,
        out ImmutableArray<ObdCalibrationId> identifiers,
        DiagnosticEvidenceReference? evidenceReference = null)
    {
        identifiers = [];
        // K-line numbers each message instead of counting the items, and the numbers are gone once they are joined.
        int first = KLineResponseParser.IsKLineSource(sourceEcu) ? 2 : 3;
        if (rawResponse.Length <= first || rawResponse[0] != 0x49 || (first == 3 && rawResponse[2] == 0))
        {
            return false;
        }

        byte part = rawResponse[1];
        int width = part switch { 0x04 => 16, 0x06 => 4, 0x0A => 20, _ => 0 };
        int count = width == 0 ? 0 : first == 2 ? (rawResponse.Length - first) / width : rawResponse[2];
        if (width == 0 || rawResponse.Length != first + (count * width))
        {
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<ObdCalibrationId>(count);
        for (int at = first; at < rawResponse.Length; at += width)
        {
            ReadOnlySpan<byte> field = rawResponse.Slice(at, width);
            string value;
            if (part == 0x06)
            {
                value = Convert.ToHexString(field);
            }
            else
            {
                // A module name has a zero between its short and long form; a calibration identifier is only padded.
                byte[] text = part == 0x0A ? [.. field.ToArray().Where(static b => b != 0)] : field.TrimEnd((byte)0).ToArray();
                if (text.Length == 0 || text.AsSpan().ContainsAnyExceptInRange((byte)0x20, (byte)0x7E))
                {
                    return false; // Not text: keep the raw reply as evidence instead of showing a made-up name.
                }

                value = Encoding.ASCII.GetString(text);
                if (HoldsAVehicleNumber(value))
                {
                    continue;
                }
            }

            builder.Add(new ObdCalibrationId(sourceEcu, value, evidenceReference, part));
        }

        identifiers = builder.ToImmutable();
        return true;
    }

    /// <summary>Whether any word of the text has the form of a vehicle number. Such text is never kept as identity.</summary>
    internal static bool HoldsAVehicleNumber(string text) => text
        .Split([.. text.Where(static c => !char.IsAsciiLetterOrDigit(c)).Distinct()])
        .Any(static word => word.Length == 17
            && word.All(static c => char.IsAsciiDigit(c) || (char.IsAsciiLetterUpper(c) && c is not ('I' or 'O' or 'Q'))));
}
