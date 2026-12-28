using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Scope;

/// <summary>One cell of an export. A cell without a usable number has no value: it is never zero.</summary>
public readonly record struct ScopeSample(SampleValidity Validity, decimal? Value);

/// <summary>One channel, in the unit the file declares. Values are not converted.</summary>
public sealed record ScopeChannel(string Name, string Unit, ImmutableArray<ScopeSample> Samples);

/// <param name="Seconds">Time of each row in seconds, as the scope gave it: 0 is its own trigger or start.</param>
public sealed record ScopeCapture(string SourceName, ImmutableArray<decimal> Seconds, ImmutableArray<ScopeChannel> Channels);

/// <summary>Either a capture, or why the whole file was refused.</summary>
public sealed record ScopeImportResult(ScopeCapture? Capture, string? Problem);

/// <summary>
/// Reads an oscilloscope CSV export: names and units in one header line, or units on the line below. The decimal point
/// is a dot whatever the language of the PC. The file is untrusted, so it is bounded and refused when unclear.
/// </summary>
public static class ScopeCsvImporter
{
    public const int MaxFileBytes = 8 * 1024 * 1024;
    public const int MaxRows = 200_000;
    public const int MaxChannels = 8;
    private const int MaxNameLength = 64;

    public static ScopeImportResult Parse(ReadOnlySpan<byte> fileBytes, string sourceName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceName);
        if (fileBytes.Length > MaxFileBytes)
        {
            return Refused($"The file is larger than {MaxFileBytes} bytes.");
        }

        using var reader = new StringReader(Text(fileBytes));
        int lineNumber = 0;
        string? Next()
        {
            string? line;
            do
            {
                line = reader.ReadLine();
                lineNumber++;
            }
            while (line is not null && line.AsSpan().Trim().IsEmpty);

            return line;
        }

        if (Next() is not { } header)
        {
            return Refused("The file has no header line.");
        }

        char delimiter = header.Contains(';') ? ';' : header.Contains('\t') ? '\t' : ',';
        string[] names = Cells(header, delimiter);
        if (names.Length < 2)
        {
            return Refused("The header needs a time column and at least one channel.");
        }

        if (names.Length - 1 > MaxChannels)
        {
            return Refused($"The file has more than {MaxChannels} channels.");
        }

        string[] units = new string[names.Length];
        string? row = Next();
        if (row is not null && Cells(row, delimiter) is var below && below.All(static c => c.Length == 0 || (c[0] == '(' && c[^1] == ')')))
        {
            for (int i = 0; i < names.Length; i++)
            {
                units[i] = i < below.Length ? below[i].Trim('(', ')') : string.Empty;
            }

            row = Next();
        }
        else
        {
            for (int i = 0; i < names.Length; i++)
            {
                int open = names[i].LastIndexOf('(');
                bool has = open >= 0 && names[i].EndsWith(')');
                units[i] = has ? names[i][(open + 1)..^1] : string.Empty;
                names[i] = has ? names[i][..open].TrimEnd() : names[i];
            }
        }

        decimal perSecond = units[0] switch { "s" => 1m, "ms" => 1_000m, "us" or "µs" or "μs" => 1_000_000m, _ => 0m };
        if (perSecond == 0m)
        {
            return Refused("The time unit must be given as (s), (ms) or (us).");
        }

        for (int i = 1; i < names.Length; i++)
        {
            if (units[i] is not ("V" or "mV" or "A"))
            {
                return Refused($"Channel {i} needs a unit of (V), (mV) or (A).");
            }
        }

        var seconds = ImmutableArray.CreateBuilder<decimal>();
        ImmutableArray<ScopeSample>.Builder[] samples = [.. Enumerable.Range(1, names.Length - 1).Select(static _ => ImmutableArray.CreateBuilder<ScopeSample>())];
        for (; row is not null; row = Next())
        {
            string[] cells = Cells(row, delimiter);
            if (cells.Length > names.Length || !TryNumber(cells[0], out decimal time))
            {
                return Refused($"Line {lineNumber} has no readable time or too many columns.");
            }

            decimal at = time / perSecond;
            if (seconds.Count > 0 && at < seconds[^1])
            {
                return Refused($"Line {lineNumber}: the time goes backwards.");
            }

            if (seconds.Count == MaxRows)
            {
                return Refused($"The file has more than {MaxRows} rows.");
            }

            seconds.Add(at);
            for (int i = 1; i < names.Length; i++)
            {
                string cell = i < cells.Length ? cells[i] : string.Empty;
                samples[i - 1].Add(cell.Length == 0 ? new ScopeSample(SampleValidity.Missing, null)
                    : TryNumber(cell, out decimal value) ? new ScopeSample(SampleValidity.Valid, value)
                    : new ScopeSample(SampleValidity.Invalid, null));
            }
        }

        if (seconds.Count == 0)
        {
            return Refused("The file has a header but no rows.");
        }

        return new ScopeImportResult(
            new ScopeCapture(
                SafeName(sourceName[(sourceName.LastIndexOfAny(['/', '\\']) + 1)..]),
                seconds.ToImmutable(),
                [.. samples.Select((channel, i) => new ScopeChannel(SafeName(names[i + 1]), units[i + 1], channel.ToImmutable()))]),
            null);
    }

    private static ScopeImportResult Refused(string problem) => new(null, problem);

    private static bool TryNumber(string cell, out decimal value) =>
        decimal.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string[] Cells(string line, char delimiter) => [.. line.Split(delimiter).Select(static c => c.Trim().Trim('"').Trim())];

    private static string SafeName(string name)
    {
        string safe = ShareSafeText.Scrub(name);
        return safe.Length > MaxNameLength ? safe[..MaxNameLength] : safe;
    }

    private static string Text(ReadOnlySpan<byte> bytes)
    {
        ReadOnlySpan<byte> mark = [0xEF, 0xBB, 0xBF];
        if (bytes.StartsWith(mark))
        {
            bytes = bytes[mark.Length..];
        }

        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }
}
