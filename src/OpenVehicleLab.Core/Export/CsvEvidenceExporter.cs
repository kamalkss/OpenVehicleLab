using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// Incremental, read-only, formula-safe long-form CSV exporter with paired manifest.json
/// and atomic same-filesystem directory publication.
/// </summary>
public static class CsvEvidenceExporter
{
    public const string ExportFormatVersion = "ovl-csv-1.0";
    public const string CsvFileName = "observations.csv";
    public const string ManifestFileName = "manifest.json";
    private static readonly UTF8Encoding Utf8NoBom = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true
    );
    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private const string HeaderLine =
        "append_index,record_kind,origin,acquisition_method,segment_id,ticks,signal_id,value,unit,validity,availability,quality_note,decoder_version";

    public static async Task<CsvExportResult> ExportAsync(
        ICommittedEvidenceReader reader,
        string outputDirectory,
        ISyntheticDecoder? decoder = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException(
                "Output directory must not be empty.",
                nameof(outputDirectory)
            );
        }

        string fullOutputDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (Directory.Exists(fullOutputDir) || File.Exists(fullOutputDir))
        {
            throw new IOException(
                $"Export destination already exists and will not be overwritten: '{fullOutputDir}'."
            );
        }

        string? parentDir = Path.GetDirectoryName(fullOutputDir);
        if (string.IsNullOrEmpty(parentDir))
        {
            throw new ArgumentException(
                $"Invalid export output directory '{outputDirectory}'.",
                nameof(outputDirectory)
            );
        }

        Directory.CreateDirectory(parentDir);
        string stagingDir = Path.Combine(parentDir, $".ovl-export-staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);
        try
        {
            string stagingCsvPath = Path.Combine(stagingDir, CsvFileName);
            string stagingManifestPath = Path.Combine(stagingDir, ManifestFileName);
            EvidenceSnapshotHeader header = reader.Header;
            using var evidenceHasher = new CanonicalEvidenceStreamHasher(header);
            using CanonicalInterpretationStreamHasher? interpHasher = decoder is not null
                ? new CanonicalInterpretationStreamHasher(decoder, header.CommitCursor)
                : null;
            long rowCount = 0;
            long knownLost = 0;
            bool hasUnknownLoss = header.CompletenessReasons.Contains(
                "UnknownSourceLoss",
                StringComparer.Ordinal
            );
            bool hasUnknownTail = header.CompletenessReasons.Contains(
                "UnknownTail",
                StringComparer.Ordinal
            );
            string csvSha256;
            using (var csvHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            using (
                var fileStream = new FileStream(
                    stagingCsvPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    65536,
                    FileOptions.SequentialScan
                )
            )
            {
                WriteLineUtf8(fileStream, csvHash, HeaderLine);
                await foreach (
                    AssembledRecord record in reader
                        .ReadRecordsAsync(cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    evidenceHasher.WriteRecord(record);
                    if (record.Kind == RecordKind.QualityEvent && record.Quality is not null)
                    {
                        if (
                            record.Quality.Kind == QualityKind.KnownGap
                            && record.Quality.KnownCount.HasValue
                        )
                        {
                            knownLost = checked(knownLost + record.Quality.KnownCount.Value);
                        }
                        else if (record.Quality.Kind == QualityKind.UnknownGap)
                        {
                            hasUnknownLoss = true;
                        }
                        else if (record.Quality.Kind == QualityKind.QueueOverflow)
                        {
                            if (record.Quality.KnownCount.HasValue)
                            {
                                knownLost = checked(knownLost + record.Quality.KnownCount.Value);
                            }
                            else
                            {
                                hasUnknownLoss = true;
                            }
                        }
                    }

                    string csvRow;
                    if (decoder is not null && interpHasher is not null)
                    {
                        InterpretedRecord interpreted = decoder.Interpret(record);
                        interpHasher.WriteEntry(interpreted);
                        csvRow = BuildInterpretedRow(header, record, interpreted);
                    }
                    else
                    {
                        csvRow = BuildOriginalRow(header, record);
                    }

                    WriteLineUtf8(fileStream, csvHash, csvRow);
                    rowCount = checked(rowCount + 1);
                }

                await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
                Span<byte> hashBytes = stackalloc byte[SHA256.HashSizeInBytes];
                csvHash.GetHashAndReset(hashBytes);
                csvSha256 = "sha256:" + Convert.ToHexStringLower(hashBytes);
            }

            string evidenceDigest = evidenceHasher.Complete(cancellationToken);
            string? interpretationDigest = interpHasher?.Complete(
                evidenceDigest,
                cancellationToken
            );
            var manifest = new ExportManifestDocument(
                ExportFormatVersion: ExportFormatVersion,
                SessionId: header.SessionId,
                Origin: header.Provenance.Origin.ToString(),
                AcquisitionMethod: header.Provenance.AcquisitionMethod.ToString(),
                EvidenceSchemaVersion: header.SchemaVersion,
                CanonicalVersion: header.CanonicalVersion,
                EvidenceDigest: evidenceDigest,
                InterpretationVersion: decoder is not null
                    ? CanonicalInterpretationStreamHasher.FormatVersion
                    : null,
                InterpretationDigest: interpretationDigest,
                DecoderId: decoder?.DecoderId,
                DecoderVersion: decoder?.DecoderVersion,
                DefinitionId: decoder?.DefinitionId,
                DefinitionVersion: decoder?.DefinitionVersion,
                CommitCursor: header.CommitCursor,
                RuntimeState: header.RuntimeState.ToString(),
                OperationalOutcome: header.OperationalOutcome.ToString(),
                Completeness: header.Completeness.ToString(),
                CompletenessReasons: [.. header.CompletenessReasons],
                KnownLostCount: knownLost,
                HasUnknownLoss: hasUnknownLoss || hasUnknownTail,
                HasUnknownTail: hasUnknownTail,
                ExportedRowCount: rowCount,
                RowCoveragePolicy: decoder is not null
                    ? "AllCommittedRecordsWithVersionedDecoderProjection"
                    : "AllCommittedRecordsOriginalRepresentation",
                CsvFileName: CsvFileName,
                CsvArtifactSha256: csvSha256,
                CsvLineEnding: "LF",
                CsvEncoding: "UTF-8-no-BOM",
                ClockSegments:
                [
                    .. header.ClockSegments.Select(s => new ManifestClockSegment(
                        s.Segment.SegmentId,
                        s.Segment.SourceId,
                        s.Segment.ClockKind,
                        s.Segment.TickFrequencyHz,
                        s.Segment.BootId,
                        s.StartedAtAppend
                    )),
                ],
                Limitations:
                [
                    "CSV is a lossy analytical projection; the SQLite session snapshot remains the authoritative original evidence artifact.",
                    "Spreadsheet formula-injection neutralization prefixes untrusted text fields starting with =,+,-,@,TAB,CR with an apostrophe; this is a consumer-oriented mitigation, not a guarantee across all spreadsheet applications.",
                    "Cross-segment tick subtraction is undefined; interpret ticks strictly within each declared clock segment.",
                ]
            );
            string manifestJson = JsonSerializer.Serialize(manifest, ManifestJsonOptions) + "\n";
            await File.WriteAllBytesAsync(
                    stagingManifestPath,
                    Utf8NoBom.GetBytes(manifestJson),
                    cancellationToken
                )
                .ConfigureAwait(false);
            // Atomic same-filesystem directory publication.
            Directory.Move(stagingDir, fullOutputDir);
            return new CsvExportResult(
                fullOutputDir,
                Path.Combine(fullOutputDir, CsvFileName),
                Path.Combine(fullOutputDir, ManifestFileName),
                ExportFormatVersion,
                rowCount,
                evidenceDigest,
                interpretationDigest,
                csvSha256,
                header.Completeness,
                decoder?.DecoderId,
                decoder?.DecoderVersion
            );
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    private static string BuildOriginalRow(EvidenceSnapshotHeader header, AssembledRecord record)
    {
        string signalId = string.Empty;
        string value = string.Empty;
        string unit = string.Empty;
        string validity = string.Empty;
        string availability = string.Empty;
        string qualityNote = string.Empty;
        switch (record.Kind)
        {
            case RecordKind.SyntheticSample when record.Sample is not null:
                signalId = record.Sample.SignalId;
                value = record.Sample.Value.HasValue
                    ? CsvFormatting.FormatFixedPoint(record.Sample.Value.Value)
                    : string.Empty;
                unit = record.Sample.Unit ?? string.Empty;
                validity = record.Sample.Validity.ToString();
                availability = record.Sample.Availability.ToString();
                break;
            case RecordKind.RawBytes when record.RawPayload is not null:
                signalId = record.Channel ?? record.RawPayload.FormatId;
                value = string.Empty;
                validity = SampleValidity.Missing.ToString();
                availability = CapabilityAvailability.NotApplicable.ToString();
                qualityNote = $"raw:{record.RawPayload.FormatId}:{record.RawPayload.Length}B";
                break;
            case RecordKind.QualityEvent when record.Quality is not null:
                signalId = record.Channel ?? string.Empty;
                value = string.Empty;
                validity = SampleValidity.Missing.ToString();
                availability = CapabilityAvailability.NotApplicable.ToString();
                qualityNote = FormatQualityNote(record.Quality);
                break;
        }

        return JoinCsvRow(
            record.AppendIndex,
            record.Kind.ToString(),
            header.Provenance.Origin.ToString(),
            header.Provenance.AcquisitionMethod.ToString(),
            record.Timestamp.SegmentId,
            record.Timestamp.Ticks,
            signalId,
            value,
            unit,
            validity,
            availability,
            qualityNote,
            decoderVersion: string.Empty
        );
    }

    private static string BuildInterpretedRow(
        EvidenceSnapshotHeader header,
        AssembledRecord record,
        InterpretedRecord interpreted
    )
    {
        string value = interpreted.Value.HasValue
            ? CsvFormatting.FormatFixedPoint(interpreted.Value.Value)
            : string.Empty;
        string qualityNote =
            record.Kind == RecordKind.QualityEvent && record.Quality is not null
                ? FormatQualityNote(record.Quality)
                : interpreted.FailureReason ?? string.Empty;
        return JoinCsvRow(
            record.AppendIndex,
            record.Kind.ToString(),
            header.Provenance.Origin.ToString(),
            header.Provenance.AcquisitionMethod.ToString(),
            record.Timestamp.SegmentId,
            record.Timestamp.Ticks,
            interpreted.SignalId ?? record.Channel ?? string.Empty,
            value,
            interpreted.Unit ?? string.Empty,
            interpreted.Validity.ToString(),
            interpreted.Availability.ToString(),
            qualityNote,
            decoderVersion: $"{interpreted.DecoderId}@{interpreted.DecoderVersion}"
        );
    }

    private static string JoinCsvRow(
        long appendIndex,
        string recordKind,
        string origin,
        string acquisitionMethod,
        int segmentId,
        long ticks,
        string signalId,
        string trustedNumericValue,
        string unit,
        string validity,
        string availability,
        string qualityNote,
        string decoderVersion
    )
    {
        return string.Join(
            ',',
            appendIndex.ToString(CultureInfo.InvariantCulture),
            CsvFormatting.FormatTrustedCell(recordKind),
            CsvFormatting.FormatTrustedCell(origin),
            CsvFormatting.FormatTrustedCell(acquisitionMethod),
            segmentId.ToString(CultureInfo.InvariantCulture),
            ticks.ToString(CultureInfo.InvariantCulture),
            CsvFormatting.FormatUntrustedCell(signalId),
            CsvFormatting.FormatTrustedCell(trustedNumericValue),
            CsvFormatting.FormatUntrustedCell(unit),
            CsvFormatting.FormatTrustedCell(validity),
            CsvFormatting.FormatTrustedCell(availability),
            CsvFormatting.FormatUntrustedCell(qualityNote),
            CsvFormatting.FormatUntrustedCell(decoderVersion)
        );
    }

    private static string FormatQualityNote(Acquisition.QualityEvent q)
    {
        string countPart = q.KnownCount.HasValue
            ? $"count={q.KnownCount.Value.ToString(CultureInfo.InvariantCulture)}"
            : "count=unknown";
        return $"{q.Kind}:{q.Stage}:{countPart}";
    }

    private static void WriteLineUtf8(FileStream stream, IncrementalHash hash, string line)
    {
        byte[] bytes = Utf8NoBom.GetBytes(line + "\n");
        hash.AppendData(bytes);
        stream.Write(bytes);
    }

    internal static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
