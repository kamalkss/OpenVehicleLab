using System.Globalization;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded read-only CSV file observation source emitting ReportedSample (SampleObservationEvent) records
/// into RecordingCoordinator/SQLite without fabricating raw ECU bytes or asserting Verified provenance.
/// Creates a new ClockSegment on timestamp discontinuities rather than silently sorting records.
/// </summary>
public sealed class CsvImportObservationSource : IObservationSource
{
    private readonly CsvImportOptions _options;
    private readonly SingleUseSourceGuard _guard = new();

    public CsvImportObservationSource(CsvImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.ColumnMappings.IsDefault || options.ColumnMappings.All(static m => !m.IncludeInImport))
        {
            throw new ArgumentException("At least one included CSV column/signal mapping is required.", nameof(options));
        }

        _options = options;
        SourceSha256Hex = CsvSignalMapper.ComputeFileSha256Hex(options.FilePath);

        string sourceId = string.IsNullOrWhiteSpace(options.SourceId) ? "ovl.import.csv" : options.SourceId.Trim();
        string scenarioId = options.FormatKind == CsvFormatKind.CarScannerLong
            ? "csv-import-carscanner-long"
            : "csv-import-generic-wide";

        // Even if the user declares Physical origin, FileImport provenance MUST remain Unverified.
        Descriptor = new SourceDescriptor(
            new Provenance(
                options.DeclaredOrigin,
                AcquisitionMethod.FileImport,
                ProvenanceVerification.Unverified,
                sourceId,
                "1.0.0",
                generatorId: null,
                generatorVersion: null,
                scenarioId: scenarioId,
                scenarioVersion: "1.0",
                scenarioContentHash: $"sha256:{SourceSha256Hex}",
                seed: null),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: null);
    }

    public SourceDescriptor Descriptor { get; }
    public string SourceSha256Hex { get; }
    public int ImportedRowCount { get; private set; }
    public int RepeatedHeadersSkipped { get; private set; }
    public int ClockSegmentCount { get; private set; }

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return ReadCoreAsync(cancellationToken, CancellationToken.None);
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken)
    {
        _guard.AcquireForEnumeration();
        using CancellationTokenSource? linkedCts =
            readToken.CanBeCanceled && enumeratorToken.CanBeCanceled && readToken != enumeratorToken
                ? CancellationTokenSource.CreateLinkedTokenSource(readToken, enumeratorToken)
                : null;
        CancellationToken ct = linkedCts?.Token ?? (readToken.CanBeCanceled ? readToken : enumeratorToken);

        await using var stream = new FileStream(_options.FilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var textReader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var csv = new CsvStreamReader(textReader, _options.Delimiter);

        List<string>? headerRow = csv.ReadNextRow(ct);
        if (headerRow is null || headerRow.Count == 0)
        {
            throw new InvalidDataException("CSV file is empty or contains no header row.");
        }

        // Without a timestamp column there is no time to claim, whatever kind was requested.
        bool hasTimeColumn = _options.TimestampKind != CsvTimestampKind.MissingTime && _options.TimestampColumnIndex.HasValue;
        CsvTimestampKind effectiveKind = hasTimeColumn ? _options.TimestampKind : CsvTimestampKind.MissingTime;
        string clockKind = effectiveKind switch
        {
            CsvTimestampKind.RelativeSeconds => "import-relative-seconds",
            CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone => "import-wall-clock-unspecified-tz",
            _ => NoTimeClockKind,
        };
        long tickFreqHz = effectiveKind switch
        {
            CsvTimestampKind.RelativeSeconds => 1_000_000L,
            CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone => 1_000L,
            _ => 1L,
        };

        int currentSegmentId = 1;
        int lastAllocatedSegmentId = 1;
        int? noTimeSegmentId = null;
        ClockSegmentCount = 1;
        yield return new ClockSegmentAnnouncement(CreateSegment(currentSegmentId, clockKind, tickFreqHz));

        CsvColumnMapping[] activeMappings = _options.ColumnMappings.Where(static m => m.IncludeInImport).ToArray();
        Dictionary<string, CsvColumnMapping> carScannerMap = _options.FormatKind == CsvFormatKind.CarScannerLong
            ? activeMappings.ToDictionary(static m => m.OriginalHeader.Trim(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, CsvColumnMapping>(StringComparer.OrdinalIgnoreCase);

        int pidCol = FindHeaderIndex(headerRow, "PID", "PARAMETER", "SENSOR") ?? 1;
        int valCol = FindHeaderIndex(headerRow, "VALUE", "VAL") ?? 2;
        int unitCol = FindHeaderIndex(headerRow, "UNITS", "UNIT") ?? 3;

        long rowIndex = 0;
        long? prevTicks = null;
        long seq = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            List<string>? row = csv.ReadNextRow(ct);
            if (row is null)
            {
                break;
            }

            if (row.All(static c => string.IsNullOrWhiteSpace(c)))
            {
                continue;
            }

            if (IsRepeatedHeaderRow(row, headerRow))
            {
                RepeatedHeadersSkipped++;
                continue;
            }

            rowIndex++;
            if (rowIndex > CsvImportLimits.MaxDataRows)
            {
                throw new InvalidDataException($"CSV data row count exceeded bounded limit ({CsvImportLimits.MaxDataRows}); import aborted without silent truncation.");
            }

            long rowTicks;
            int rowSegmentId;
            if (hasTimeColumn
                && _options.TimestampColumnIndex!.Value < row.Count
                && CsvSignalMapper.TryParseTimestamp(
                    row[_options.TimestampColumnIndex.Value],
                    _options.TimestampKind,
                    _options.DecimalSeparator,
                    out long parsedTicks))
            {
                if (prevTicks.HasValue && parsedTicks < prevTicks.Value)
                {
                    // Clock discontinuity: never silently sort backwards timestamps; open a fresh ClockSegment.
                    currentSegmentId = lastAllocatedSegmentId = CheckedNextSegmentId(lastAllocatedSegmentId);
                    ClockSegmentCount++;
                    yield return new ClockSegmentAnnouncement(CreateSegment(currentSegmentId, clockKind, tickFreqHz));
                }

                rowTicks = parsedTicks;
                rowSegmentId = currentSegmentId;
                prevTicks = parsedTicks;
            }
            else if (!hasTimeColumn)
            {
                rowTicks = rowIndex;
                rowSegmentId = currentSegmentId;
            }
            else
            {
                // F-DG1: a row of a timed CSV with a blank/unparseable/out-of-range timestamp has UNKNOWN measurement time.
                // It must never receive an invented tick inside the timed segment (that would look like a genuine
                // sample time). It goes into a distinct "import-no-time" segment where ticks are only the data-row
                // ordinal (row order, not time). Timed rows around it keep their real source times and segment.
                if (noTimeSegmentId is null)
                {
                    noTimeSegmentId = lastAllocatedSegmentId = CheckedNextSegmentId(lastAllocatedSegmentId);
                    ClockSegmentCount++;
                    yield return new ClockSegmentAnnouncement(CreateSegment(noTimeSegmentId.Value, NoTimeClockKind, 1L));
                }

                rowTicks = rowIndex;
                rowSegmentId = noTimeSegmentId.Value;
            }

            var timestamp = new ClockTimestamp(rowSegmentId, rowTicks);

            if (_options.FormatKind == CsvFormatKind.CarScannerLong)
            {
                if (pidCol >= row.Count)
                {
                    continue;
                }

                string pidName = row[pidCol].Trim();
                if (!carScannerMap.TryGetValue(pidName, out CsvColumnMapping? mapping))
                {
                    continue;
                }

                string rawCell = valCol < row.Count ? row[valCol] : string.Empty;
                string rowUnit = unitCol < row.Count && !string.IsNullOrWhiteSpace(row[unitCol])
                    ? CsvSignalMapper.NormalizeUnit(row[unitCol])
                    : mapping.NormalizedUnit;

                seq++;
                yield return CreateSampleEvent(timestamp, mapping.TargetSignalId, rowUnit, rawCell, _options.DecimalSeparator, seq);
            }
            else
            {
                foreach (CsvColumnMapping mapping in activeMappings)
                {
                    string rawCell = mapping.ColumnIndex < row.Count ? row[mapping.ColumnIndex] : string.Empty;
                    seq++;
                    yield return CreateSampleEvent(timestamp, mapping.TargetSignalId, mapping.NormalizedUnit, rawCell, _options.DecimalSeparator, seq);
                }
            }

            ImportedRowCount++;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private const string NoTimeClockKind = "import-no-time";

    private static int CheckedNextSegmentId(int lastAllocated)
    {
        int next = lastAllocated + 1;
        if (next > EvidenceLimits.DefaultMaxClockSegments)
        {
            throw new InvalidDataException($"Timestamp discontinuities exceeded maximum clock segment limit ({EvidenceLimits.DefaultMaxClockSegments}).");
        }

        return next;
    }

    private ClockSegment CreateSegment(int segmentId, string clockKind, long tickFreqHz) =>
        new(
            segmentId,
            Descriptor.Provenance.SourceId,
            clockKind,
            tickFreqHz,
            bootId: string.Create(CultureInfo.InvariantCulture, $"csv-{SourceSha256Hex[..12]}-seg{segmentId}"),
            resolutionTicks: 1);

    private static SampleObservationEvent CreateSampleEvent(
        ClockTimestamp timestamp,
        string signalId,
        string unit,
        string rawCell,
        char decimalSeparator,
        long sequence)
    {
        SampleMeasurement measurement;
        if (CsvSignalMapper.TryParseDecimalFixedPoint(rawCell, decimalSeparator, out FixedPointValue? parsedValue, out bool isMissing)
            && parsedValue.HasValue)
        {
            measurement = new SampleMeasurement(
                signalId,
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                unit,
                parsedValue.Value);
        }
        else if (isMissing)
        {
            measurement = new SampleMeasurement(
                signalId,
                CapabilityAvailability.Unknown,
                SampleValidity.Missing,
                unit,
                value: null);
        }
        else
        {
            measurement = new SampleMeasurement(
                signalId,
                CapabilityAvailability.Unknown,
                SampleValidity.Invalid,
                unit,
                value: null);
        }

        return new SampleObservationEvent(
            timestamp,
            measurement,
            channel: "import/csv",
            sourceSequence: sequence);
    }

    private static bool IsRepeatedHeaderRow(List<string> row, List<string> headerRow)
    {
        int checkCount = Math.Min(row.Count, headerRow.Count);
        if (checkCount == 0 || row.Count < headerRow.Count)
        {
            return false;
        }

        for (int i = 0; i < checkCount; i++)
        {
            if (!string.Equals(row[i].Trim(), headerRow[i].Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static int? FindHeaderIndex(List<string> headers, params string[] names)
    {
        for (int i = 0; i < headers.Count; i++)
        {
            foreach (string name in names)
            {
                if (headers[i].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return null;
    }
}
