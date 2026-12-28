using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Export;

/// <summary>One thing that did not work.</summary>
/// <param name="Next">What the person can try, or null.</param>
public sealed record AdapterProblem(string Step, string Reason, string? Next);

/// <summary>
/// What happened with one adapter in one visit, as text a person can send. It holds no address, serial number, file path
/// or recording name: text from Windows and from the adapter is cleaned before it is written.
/// </summary>
public sealed record AdapterReport
{
    private const int MaxNameLength = 40;
    private const int MaxTextLength = 300;
    private const string Left = "[left out]";

    public required string App { get; init; }

    public required string System { get; init; }

    /// <summary>One line for each way that was searched.</summary>
    public IReadOnlyList<string> Search { get; init; } = [];

    /// <summary>For example "Bluetooth LE". Null when no adapter was chosen.</summary>
    public string? Connection { get; init; }

    /// <summary>The Bluetooth LE service or the USB speed.</summary>
    public string? Detail { get; init; }

    /// <summary>What Windows calls the device. People can choose it, so it is written only when asked for.</summary>
    public string? Name { get; init; }

    /// <summary>What the adapter says it is.</summary>
    public string? Claim { get; init; }

    public string? Chip { get; init; }

    public double? Volts { get; init; }

    public bool? AutomaticTiming { get; init; }

    /// <summary>Measured while the adapter was checked. The car was asked nothing.</summary>
    public ElmLinkStatistics? Check { get; init; }

    /// <summary>Measured during the last reading of the car.</summary>
    public ElmLinkStatistics? Reading { get; init; }

    /// <summary>What the app did by itself during the last reading, such as slowing down.</summary>
    public IReadOnlyList<string> ReadingNotes { get; init; } = [];

    public IReadOnlyList<AdapterProblem> Problems { get; init; } = [];

    public string Write(bool includeName)
    {
        var text = new StringBuilder("OPENVEHICLELAB ADAPTER REPORT").AppendLine();
        text.AppendLine(CultureInfo.InvariantCulture, $"App: {Clean(App)}").AppendLine(CultureInfo.InvariantCulture, $"System: {Clean(System)}").AppendLine();

        text.AppendLine("SEARCH");
        foreach (string line in Search.DefaultIfEmpty("Not done."))
        {
            text.AppendLine(Clean(line));
        }

        text.AppendLine().AppendLine("ADAPTER");
        text.AppendLine(CultureInfo.InvariantCulture, $"Connection: {Clean(Connection ?? "none chosen")}{(Detail is null ? string.Empty : $", {Clean(Detail)}")}");
        text.AppendLine(CultureInfo.InvariantCulture, $"Name: {(Name is null ? "not known" : includeName ? CleanName(Name) : "left out")}");
        if (Check is not { Adapter.Asked: > 0 } check)
        {
            text.AppendLine("The adapter was not checked, or the connection was not made.");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"It calls itself: {CleanClaim(Claim)}").AppendLine(CultureInfo.InvariantCulture, $"Chip: {CleanClaim(Chip)}");
            text.AppendLine(CultureInfo.InvariantCulture, $"Voltage: {(Volts is { } volts ? Number(volts, "0.0") + " V" : "not available")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"Automatic timing: {AutomaticTiming switch { true => "accepted", false => "not available", _ => "not known" }}");
            text.AppendLine(CultureInfo.InvariantCulture, $"Reply times: {string.Join(", ", check.AdapterCommands.Select(static c => $"{c.Command} {Milliseconds(c.Milliseconds)}"))}");
            Outcomes(text, check.Adapter);
            Loss(text, check);
        }

        text.AppendLine().AppendLine("READING THE CAR");
        if (Reading is not { } reading || (reading.Car.Asked == 0 && reading.Adapter.Asked == 0))
        {
            text.AppendLine("The car was not read.");
        }
        else
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Questions to the car: {reading.Car.Asked}");
            text.AppendLine(CultureInfo.InvariantCulture, $"Speed: {(reading.CarAnswersPerSecond is { } rate ? Number(rate, "0.0") + " answers per second" : "not measured")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"Typical reply: {Milliseconds(reading.Car.TypicalMs)}").AppendLine(CultureInfo.InvariantCulture, $"Slowest reply: {Milliseconds(reading.Car.SlowestMs)}");
            Outcomes(text, reading.Car);
            if (reading.Adapter.Asked > reading.Adapter.Count(ElmReplyKind.Answered))
            {
                text.AppendLine("Adapter setup:");
                Outcomes(text, reading.Adapter);
            }

            Loss(text, reading);
        }

        foreach (string note in ReadingNotes)
        {
            text.AppendLine(Clean(note));
        }

        text.AppendLine().AppendLine("PROBLEMS");
        if (Problems.Count == 0)
        {
            text.AppendLine("none noted");
        }

        foreach (AdapterProblem problem in Problems)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{Clean(problem.Step)}: {Clean(problem.Reason)}");
            if (problem.Next is { } next)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"  Next: {Clean(next)}");
            }
        }

        text.AppendLine().Append("What the adapter says about itself is its own claim. Clones often claim more than they can do.");
        return text.ToString();
    }

    private static void Outcomes(StringBuilder text, ElmReplyGroup group)
    {
        foreach (ElmReplyCount kind in group.Kinds)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  {Words(kind.Kind)}: {kind.Count}");
        }
    }

    private static void Loss(StringBuilder text, ElmLinkStatistics link)
    {
        if (link.LinkLost)
        {
            text.AppendLine("The connection was lost.");
        }
    }

    private static string Words(ElmReplyKind kind) => kind switch
    {
        ElmReplyKind.Answered => "Answered",
        ElmReplyKind.NoData => "No data",
        ElmReplyKind.Refused => "Refused by the car",
        ElmReplyKind.Damaged => "Damaged",
        ElmReplyKind.Problem => "Problem reported by the adapter",
        ElmReplyKind.NotUnderstood => "Not understood by the adapter",
        ElmReplyKind.NoReply => "No reply in time",
        _ => "Cut off by the end of the connection",
    };

    private static string Milliseconds(double? value) => value is { } ms ? Number(ms, "0") + " ms" : "not measured";

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>Takes out what could name a device, a person or a folder, and keeps error numbers such as 0x80070005.</summary>
    private static string Clean(string text)
    {
        string line = WithoutLongNumbers(WithoutPaths(OneLine(text)));
        return line.Length > MaxTextLength ? line[..MaxTextLength] : line;
    }

    private static string CleanName(string name)
    {
        string clean = Clean(name);
        return clean.Length > MaxNameLength ? clean[..MaxNameLength] : clean;
    }

    private static string OneLine(string text) => string.Concat(text.Select(static c => char.IsControl(c) ? ' ' : c)).Trim();

    /// <summary>
    /// Everything with a backslash goes: folders, network paths and Windows device ids. Rather too much than too little:
    /// a folder name can hold spaces, so without quotes the rest of the line goes too.
    /// </summary>
    private static string WithoutPaths(string line)
    {
        for (int slash = line.IndexOf('\\'); slash >= 0; slash = line.IndexOf('\\'))
        {
            int start = line.LastIndexOf(' ', slash) + 1;
            int end = line.IndexOf(' ', slash) is var space and >= 0 ? space : line.Length;
            int quote = line.LastIndexOfAny(['\'', '"'], slash);
            int closing = quote >= 0 ? line.IndexOf(line[quote], slash) : -1;
            if (closing >= 0)
            {
                (start, end) = (quote, closing + 1);
            }
            else if (slash > 0 && line[slash - 1] == ':')
            {
                end = line.Length;
            }

            line = line[..start] + Left + line[end..];
        }

        return line;
    }

    /// <summary>12 or more hex digits in a row, also in pairs or groups: addresses, serial numbers and recording names.</summary>
    private static string WithoutLongNumbers(string line)
    {
        const int AddressDigits = 12;
        var text = new StringBuilder(line.Length);
        for (int at = 0; at < line.Length;)
        {
            int end = at;
            while (end < line.Length && (char.IsAsciiHexDigit(line[end]) || line[end] is ':' or '-' or '_' or '.'))
            {
                end++;
            }

            if (end == at)
            {
                text.Append(line[at++]);
                continue;
            }

            string run = line[at..end];
            text.Append(run.Count(char.IsAsciiHexDigit) >= AddressDigits ? Left : run);
            at = end;
        }

        return text.ToString();
    }

    /// <summary>Only the known chip names and a short version are repeated. Whatever follows could be a serial number.</summary>
    private static string CleanClaim(string? claim)
    {
        if (claim is null)
        {
            return "not available";
        }

        const string Elm = "ELM327";
        const string ObdLink = "OBDLink";
        string[] words = OneLine(claim).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string first = words.FirstOrDefault(string.Empty);
        if (first.StartsWith(Elm, StringComparison.Ordinal) && IsVersion(first[Elm.Length..]))
        {
            return first;
        }

        if (first != Elm && first != ObdLink && !(first.Length is 6 or 7 && first.StartsWith("STN", StringComparison.Ordinal) && first[3..].All(char.IsAsciiDigit)))
        {
            return "an unusual answer, left out";
        }

        string known = first;
        int next = 1;
        if (first == ObdLink && words.Length > next && words[next].Length <= 3 && words[next].All(static c => char.IsAsciiLetterUpper(c) || c == '+'))
        {
            known += " " + words[next++];
        }

        return words.Length > next && IsVersion(words[next]) ? $"{known} {words[next]}" : known;
    }

    /// <summary>For example v1.5 or r3.0.1a.</summary>
    private static bool IsVersion(string word) =>
        word.Length is >= 2 and <= 8 && (word[0] is 'v' or 'r') && char.IsAsciiDigit(word[1]) &&
        word[1..^1].All(static c => char.IsAsciiDigit(c) || c == '.') && (char.IsAsciiDigit(word[^1]) || char.IsAsciiLetterLower(word[^1]));
}
