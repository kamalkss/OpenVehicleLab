using System.Globalization;
using System.Text;

namespace OpenVehicleLab.Core.Diagnostics.CheckUp;

/// <summary>Turns the names that rules and decoders use into words for a car owner.</summary>
internal static class PlainWords
{
    private const byte Live = 0x01;

    public static string From(string text)
    {
        text = ReplaceSignals(ReplaceSignals(text, "obd."), "calc.");
        text = ReplaceItems(text, "sensor on PID ", static id => OxygenPosition(id) is { } position ? $"sensor at {position}" : $"sensor for {Item(id)}");
        text = ReplaceItems(text, "PID ", Item);
        return text.Replace("0x", string.Empty, StringComparison.Ordinal).Replace("ECU", "module", StringComparison.Ordinal);
    }

    private static string ReplaceSignals(string text, string prefix)
    {
        var words = new StringBuilder();
        int from = 0;
        for (int at; (at = text.IndexOf(prefix, from, StringComparison.Ordinal)) >= 0;)
        {
            int end = at + prefix.Length;
            while (end < text.Length && (char.IsAsciiLetterLower(text[end]) || char.IsAsciiDigit(text[end]) || text[end] == '_'))
            {
                end++;
            }

            words.Append(text, from, at - from).Append(DiagnosticSensorCatalogBuilder.FormatSignalName("obd." + text[(at + prefix.Length)..end]));
            from = end;
        }

        return words.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>Replaces the introduction and the numbers after it: one, or several with commas between them.</summary>
    private static string ReplaceItems(string text, string introduction, Func<byte, string> name)
    {
        var words = new StringBuilder();
        int from = 0;
        for (int at; (at = text.IndexOf(introduction, from, StringComparison.Ordinal)) >= 0;)
        {
            int end = at + introduction.Length;
            words.Append(text, from, at - from);
            if (!TryHex(text, end, out byte id))
            {
                words.Append(introduction);
            }
            else
            {
                words.Append(name(id));
                for (end += 2; text.AsSpan(end).StartsWith(", ") && TryHex(text, end + 2, out id); end += 4)
                {
                    words.Append(", ").Append(name(id));
                }
            }

            from = end;
        }

        return words.Append(text, from, text.Length - from).ToString();
    }

    private static bool TryHex(string text, int at, out byte value)
    {
        value = 0;
        return at + 2 <= text.Length
            && (at + 2 == text.Length || !char.IsAsciiLetterOrDigit(text[at + 2]))
            && byte.TryParse(text.AsSpan(at, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>The name of a live value, or its number when it has no name.</summary>
    public static string Item(byte id) =>
        ObdPidCatalog.TryGet(id, out ObdPidDefinition? known) && known is not null ? DiagnosticSensorCatalogBuilder.FormatSignalName(known.SignalId)
        : OxygenPosition(id) is { } position ? $"Oxygen sensor, {position}"
        : ObdStatusText.Name(id) is { } name ? name
        : string.Create(CultureInfo.InvariantCulture, $"value number {id}");

    public static string Module(string? address) => ShareSafeSummary.Module(address) switch
    {
        ShareSafeSummary.UnlabelledModule => "module not named",
        { } id => id.ToUpperInvariant() switch
        {
            "7E8" or "18DAF110" => $"{id}, usually the engine",
            "7E9" or "18DAF118" => $"{id}, usually the gearbox",
            _ => $"module {id}",
        },
    };

    /// <summary>In the middle of a sentence.</summary>
    public static string Of(ReadAnswer answer) =>
        answer.HasFlag(ReadAnswer.Damaged) ? "the answer was damaged"
        : answer == ReadAnswer.Answered ? "read"
        : answer.HasFlag(ReadAnswer.Answered) ? "answered only some of the time"
        : answer.HasFlag(ReadAnswer.Refused) ? "the car refused to answer"
        : answer.HasFlag(ReadAnswer.NotOffered) ? "the car says it does not offer this"
        : answer.HasFlag(ReadAnswer.NoAnswer) ? "asked, but no answer"
        : "not asked";

    public const string NotSupportedByEobd = "Not supported by this car (EOBD)";

    public static ReadAnswer LiveAnswer(this RecordedAnswers answers, byte id) => answers.Of(Live, id);

    private static string? OxygenPosition(byte id)
    {
        int index = id switch
        {
            >= 0x14 and <= 0x1B => id - 0x14,
            >= 0x24 and <= 0x2B => id - 0x24,
            >= 0x34 and <= 0x3B => id - 0x34,
            _ => -1,
        };
        return index < 0 ? null : string.Create(CultureInfo.InvariantCulture, $"bank {(index / 4) + 1}, position {(index % 4) + 1}");
    }
}
