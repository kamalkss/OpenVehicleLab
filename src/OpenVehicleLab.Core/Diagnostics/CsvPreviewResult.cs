using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Bounded preview and mapping suggestion generated from an untrusted CSV file.</summary>
public sealed record CsvPreviewResult(
    string FileName,
    long FileBytes,
    string Sha256Hex,
    CsvFormatKind DetectedFormat,
    char Delimiter,
    char DecimalSeparator,
    int? SuggestedTimestampColumnIndex,
    CsvTimestampKind SuggestedTimestampKind,
    ImmutableArray<string> Headers,
    ImmutableArray<CsvColumnMapping> SuggestedMappings,
    ImmutableArray<ImmutableArray<string>> SampleRows,
    ImmutableArray<string> Warnings)
{
    public static CsvPreviewResult InspectFile(
        string filePath,
        CsvFormatKind? forcedFormat = null,
        char? forcedDelimiter = null,
        char? forcedDecimalSeparator = null,
        CancellationToken cancellationToken = default)
    {
        string sha256Hex = CsvSignalMapper.ComputeFileSha256Hex(filePath);
        var fileInfo = new FileInfo(filePath);

        char delimiter = forcedDelimiter ?? DetectDelimiter(filePath, cancellationToken);
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var textReader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var csv = new CsvStreamReader(textReader, delimiter);

        List<string>? headerRow = csv.ReadNextRow(cancellationToken);
        if (headerRow is null || headerRow.Count == 0)
        {
            throw new InvalidDataException("CSV file is empty or contains no header row.");
        }

        List<string> headers = CsvSignalMapper.DeduplicateHeaders(headerRow);
        var samples = ImmutableArray.CreateBuilder<ImmutableArray<string>>();
        var warnings = ImmutableArray.CreateBuilder<string>();

        for (int i = 0; i < CsvImportLimits.MaxPreviewRows; i++)
        {
            List<string>? row = csv.ReadNextRow(cancellationToken);
            if (row is null)
            {
                break;
            }

            samples.Add([.. row]);
        }

        if (samples.Count == 0)
        {
            warnings.Add("CSV file contains a header row with zero data rows.");
        }

        CsvFormatKind format = forcedFormat ?? DetectFormat(headers);
        char decimalSep = forcedDecimalSeparator ?? '.';

        int? timestampCol = null;
        CsvTimestampKind timestampKind = CsvTimestampKind.MissingTime;
        if (format == CsvFormatKind.CarScannerLong)
        {
            timestampCol = FindColumnIndex(headers, "SECONDS", "TIME");
            timestampKind = timestampCol.HasValue ? CsvTimestampKind.RelativeSeconds : CsvTimestampKind.MissingTime;
        }
        else
        {
            for (int i = 0; i < headers.Count; i++)
            {
                string lower = headers[i].ToLowerInvariant();
                if (lower.Contains("seconds", StringComparison.Ordinal) || lower == "time" || lower.StartsWith("time ", StringComparison.Ordinal) || lower.Contains("time (s)", StringComparison.Ordinal))
                {
                    timestampCol = i;
                    timestampKind = CsvTimestampKind.RelativeSeconds;
                    break;
                }

                if (lower.Contains("device time", StringComparison.Ordinal) || lower.Contains("timestamp", StringComparison.Ordinal) || lower.Contains("gps time", StringComparison.Ordinal))
                {
                    timestampCol = i;
                    timestampKind = CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone;
                    break;
                }
            }
        }

        if (timestampCol.HasValue && samples.Count > 0)
        {
            string? firstTs = timestampCol.Value < samples[0].Length ? samples[0][timestampCol.Value] : null;
            if (!string.IsNullOrWhiteSpace(firstTs)
                && !CsvSignalMapper.TryParseTimestamp(firstTs, CsvTimestampKind.RelativeSeconds, decimalSep, out _)
                && CsvSignalMapper.TryParseTimestamp(firstTs, CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone, decimalSep, out _))
            {
                timestampKind = CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone;
            }
        }

        var mappings = ImmutableArray.CreateBuilder<CsvColumnMapping>();
        if (format == CsvFormatKind.CarScannerLong)
        {
            int pidIdx = FindColumnIndex(headers, "PID", "PARAMETER", "SENSOR") ?? 1;
            int valIdx = FindColumnIndex(headers, "VALUE", "VAL") ?? 2;
            int unitIdx = FindColumnIndex(headers, "UNITS", "UNIT") ?? 3;

            var seenPids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ImmutableArray<string> row in samples)
            {
                if (pidIdx >= row.Length)
                {
                    continue;
                }

                string pidName = row[pidIdx].Trim();
                if (string.IsNullOrWhiteSpace(pidName) || !seenPids.Add(pidName))
                {
                    continue;
                }

                string rawUnit = unitIdx < row.Length ? row[unitIdx].Trim() : string.Empty;
                (string targetId, string note) = CsvSignalMapper.SuggestMapping(pidName, rawUnit);
                mappings.Add(new CsvColumnMapping(
                    valIdx,
                    pidName,
                    pidName,
                    rawUnit,
                    CsvSignalMapper.NormalizeUnit(rawUnit),
                    targetId,
                    IncludeInImport: true,
                    note));
            }
        }
        else
        {
            for (int i = 0; i < headers.Count; i++)
            {
                if (timestampCol == i)
                {
                    continue;
                }

                CsvSignalMapper.ExtractHeaderAndUnit(headerRow[i], out _, out string rawUnit);
                (string targetId, string note) = CsvSignalMapper.SuggestMapping(headerRow[i], rawUnit);
                bool includeByDefault = !headerRow[i].Contains("GPS Time", StringComparison.OrdinalIgnoreCase);
                mappings.Add(new CsvColumnMapping(
                    i,
                    headerRow[i].Trim(),
                    headers[i],
                    rawUnit,
                    CsvSignalMapper.NormalizeUnit(rawUnit),
                    targetId,
                    includeByDefault,
                    note));
            }
        }

        return new CsvPreviewResult(
            fileInfo.Name,
            fileInfo.Length,
            sha256Hex,
            format,
            delimiter,
            decimalSep,
            timestampCol,
            timestampKind,
            [.. headers],
            mappings.ToImmutable(),
            samples.ToImmutable(),
            warnings.ToImmutable());
    }

    private static char DetectDelimiter(string filePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        // F-SEC1: scan the first line in place with a hard cap instead of ReadLine(), which would
        // materialise an attacker-sized (up to MaxFileBytes) single-line file as one string.
        // The cap equals the largest header row CsvStreamReader accepts (MaxColumns fields of MaxFieldChars
        // plus separators), so legitimate files are classified exactly as before.
        const int MaxDetectScanChars = CsvImportLimits.MaxColumns * (CsvImportLimits.MaxFieldChars + 1);
        int commas = 0;
        int semis = 0;
        int tabs = 0;
        bool anyContent = false;
        for (int scanned = 0; scanned < MaxDetectScanChars; scanned++)
        {
            int c = reader.Read();
            if (c < 0 || c == '\n' || c == '\r')
            {
                break;
            }

            switch (c)
            {
                case ',':
                    commas++;
                    break;
                case ';':
                    semis++;
                    break;
                case '\t':
                    tabs++;
                    break;
            }

            anyContent |= !char.IsWhiteSpace((char)c);
        }

        if (!anyContent)
        {
            return ',';
        }

        if (semis > commas && semis >= tabs)
        {
            return ';';
        }

        if (tabs > commas && tabs > semis)
        {
            return '\t';
        }

        return ',';
    }

    private static CsvFormatKind DetectFormat(IReadOnlyList<string> headers)
    {
        bool hasSeconds = headers.Any(static h => h.Equals("SECONDS", StringComparison.OrdinalIgnoreCase));
        bool hasPid = headers.Any(static h => h.Equals("PID", StringComparison.OrdinalIgnoreCase));
        bool hasValue = headers.Any(static h => h.Equals("VALUE", StringComparison.OrdinalIgnoreCase));
        bool hasUnits = headers.Any(static h => h.Equals("UNITS", StringComparison.OrdinalIgnoreCase));
        return hasSeconds && hasPid && hasValue && hasUnits
            ? CsvFormatKind.CarScannerLong
            : CsvFormatKind.GenericWide;
    }

    private static int? FindColumnIndex(List<string> headers, params string[] names)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            foreach (string name in names)
            {
                if (headers[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return null;
    }
}
