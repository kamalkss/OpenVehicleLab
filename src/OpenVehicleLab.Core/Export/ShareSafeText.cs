using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// Free text a person wrote, such as a note or a citation, made safe to share: anything that looks like a VIN, a device
/// address or a file path is replaced.
/// </summary>
public static class ShareSafeText
{
    public static string Scrub(string? text) => string.Join(' ', (text ?? string.Empty)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        .Select(Word));

    /// <summary>The same limits with their free text made safe to share.</summary>
    public static RuleThresholdPack Scrub(RuleThresholdPack pack)
    {
        ArgumentNullException.ThrowIfNull(pack);
        return pack.Thresholds.IsDefaultOrEmpty
            ? pack
            : new RuleThresholdPack([.. pack.Thresholds.Select(static t => t with { Source = Scrub(t.Source), Citation = Scrub(t.Citation) })]);
    }

    private static string Word(string word)
    {
        if (HasDeviceAddress(word))
        {
            return "[redacted-address]";
        }

        // A web address looks like a path to the check below, so only the VIN test is applied to it.
        bool web = word.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || word.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        // So does a closing tag such as "</b>", which is only text and is encoded where it is shown.
        string plain = WithoutClosingTags(word);
        string checkedText = DiagnosticResearchLinkBuilder.SanitizeText(web ? plain.Replace('/', ' ') : plain);
        return web && !checkedText.Contains("[redacted", StringComparison.Ordinal) ? word : checkedText.Contains("[redacted", StringComparison.Ordinal) ? "[redacted]" : word;
    }

    private static string WithoutClosingTags(string word)
    {
        for (int open = word.IndexOf("</", StringComparison.Ordinal); open >= 0; open = word.IndexOf("</", open + 1, StringComparison.Ordinal))
        {
            int end = open + 2;
            while (end < word.Length && char.IsAsciiLetter(word[end]))
            {
                end++;
            }

            if (end > open + 2 && end < word.Length && word[end] == '>')
            {
                word = string.Concat(word.AsSpan(0, open), " ", word.AsSpan(end + 1));
            }
        }

        return word;
    }

    /// <summary>Six pairs of hex digits with ':' or '-' between them.</summary>
    private static bool HasDeviceAddress(string word)
    {
        const int Length = 17;
        for (int start = 0; start + Length <= word.Length; start++)
        {
            int i = 0;
            while (i < Length && (i % 3 == 2 ? word[start + i] is ':' or '-' : char.IsAsciiHexDigit(word[start + i])))
            {
                i++;
            }

            if (i == Length)
            {
                return true;
            }
        }

        return false;
    }
}
