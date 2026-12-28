using System.Text.Json;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// Writes the received CAN data frames of a finished recording in the CSV format of the SavvyCAN program, with a manifest for
/// everything that format cannot hold. The recording is only read. The output folder appears complete or not at all.
/// </summary>
public static class SavvyCanCsvExporter
{
    public const string ExportFormatVersion = "ovl-savvycan-1.0";
    public const string HeaderLine = "Time Stamp,ID,Extended,Dir,Bus,LEN,D1,D2,D3,D4,D5,D6,D7,D8";
    public const string ManifestFileName = "manifest.json";

    /// <summary>Most quality events written out one by one. The manifest says how many more there were.</summary>
    public const int MaxListedQualityEvents = 10_000;

    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };

    /// <summary>The caller keeps ownership of <paramref name="reader"/>. <paramref name="outputDirectory"/> must not exist yet.</summary>
    /// <exception cref="IOException">The output folder already exists.</exception>
    /// <exception cref="InvalidDataException">There is nothing to export, or a time cannot be written.</exception>
    public static async Task<SavvyCanExportResult> ExportAsync(
        ICommittedEvidenceReader reader,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDirectory));
        if (Directory.Exists(target) || File.Exists(target))
        {
            throw new IOException($"Export destination already exists and will not be overwritten: '{target}'.");
        }

        string parent = Path.GetDirectoryName(target)
            ?? throw new ArgumentException($"Invalid export output directory '{outputDirectory}'.", nameof(outputDirectory));
        Directory.CreateDirectory(parent);
        string staging = Path.Combine(parent, $".ovl-export-staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            SavvyCanManifestDocument manifest = await WriteFilesAsync(reader, staging, cancellationToken).ConfigureAwait(false);
            byte[] json = [.. JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJsonOptions), (byte)'\n'];
            await File.WriteAllBytesAsync(Path.Combine(staging, ManifestFileName), json, cancellationToken).ConfigureAwait(false);
            Directory.Move(staging, target);
            return new SavvyCanExportResult(
                target,
                [.. manifest.Files],
                Path.Combine(target, ManifestFileName),
                manifest.FrameCount,
                manifest.RemoteRequestsLeftOut,
                manifest.ErrorFramesLeftOut,
                manifest.UnreadableRecords,
                manifest.GapRecordCount,
                manifest.KnownLostCount,
                manifest.EvidenceDigest,
                manifest.Origin,
                reader.Header.Completeness);
        }
        catch
        {
            CsvEvidenceExporter.TryDeleteDirectory(staging);
            throw;
        }
    }

    private static async Task<SavvyCanManifestDocument> WriteFilesAsync(ICommittedEvidenceReader reader, string directory, CancellationToken cancellationToken)
    {
        EvidenceSnapshotHeader header = reader.Header;
        using var hasher = new CanonicalEvidenceStreamHasher(header);
        var writers = new SortedDictionary<int, SavvyCanSegmentWriter>();
        var events = new List<SavvyCanManifestQualityEvent>();
        long frames = 0, remote = 0, errors = 0, unreadable = 0, other = 0, gaps = 0, lost = 0, notListed = 0;
        SavvyCanExportFile[] files;
        try
        {
            await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
            {
                hasher.WriteRecord(record);
                if (record.Quality is { } quality)
                {
                    if (quality.Kind is QualityKind.KnownGap or QualityKind.UnknownGap or QualityKind.QueueOverflow)
                    {
                        gaps++;
                        lost = checked(lost + (quality.KnownCount ?? 0));
                    }

                    if (events.Count < MaxListedQualityEvents)
                    {
                        events.Add(ToManifest(record, quality));
                    }
                    else
                    {
                        notListed++;
                    }

                    continue;
                }

                if (record.Kind != RecordKind.RawBytes || record.RawPayload?.FormatId != CanRawEnvelopeV1.FormatId)
                {
                    other++;
                    continue;
                }

                CanRawEnvelopeV1 frame;
                try
                {
                    frame = CanRawEnvelopeV1.Decode(record.RawPayload);
                }
                catch (InvalidDataException)
                {
                    unreadable++;
                    continue;
                }

                if (frame.IsErrorFrame)
                {
                    errors++;
                    continue;
                }

                if (frame.IsRemoteRequest)
                {
                    remote++;
                    continue;
                }

                int clock = record.Timestamp.SegmentId;
                if (!writers.TryGetValue(clock, out SavvyCanSegmentWriter? writer))
                {
                    writer = new SavvyCanSegmentWriter(directory, header.ClockSegments.First(s => s.Segment.SegmentId == clock).Segment);
                    writers.Add(clock, writer);
                }

                writer.Write(record.Timestamp.Ticks, frame);
                frames++;
            }

            files = [.. writers.Values.Select(static w => w.Complete())];
        }
        finally
        {
            foreach (SavvyCanSegmentWriter writer in writers.Values)
            {
                writer.Dispose();
            }
        }

        if (files.Length == 0)
        {
            throw new InvalidDataException("The session has no CAN data frames to export.");
        }

        return new SavvyCanManifestDocument(
            ExportFormatVersion,
            header.SessionId,
            header.Provenance.Origin.ToString(),
            header.Provenance.AcquisitionMethod.ToString(),
            hasher.Complete(cancellationToken),
            header.CommitCursor,
            header.RuntimeState.ToString(),
            header.OperationalOutcome.ToString(),
            header.Completeness.ToString(),
            [.. header.CompletenessReasons],
            lost,
            gaps,
            frames,
            remote,
            errors,
            unreadable,
            other,
            files,
            [.. events],
            notListed,
            [
                "The SQLite session stays the original evidence. These files are a copy for viewing.",
                "Each clock has its own file. Times in different files cannot be compared.",
                "Time Stamp is the recorded clock in microseconds, not a date. Frames within one clock step share a time.",
                "The CSV format cannot show lost frames. A pause between two rows may be a loss: see QualityEvents.",
                "Remote requests and error frames are counted here and left out of the CSV, where they would look like data.",
                "Raw frames of a real car can contain private data such as the vehicle identification number. Do not share them unchecked.",
            ]);
    }

    private static SavvyCanManifestQualityEvent ToManifest(AssembledRecord record, QualityEvent quality) =>
        new(record.AppendIndex, record.Timestamp.SegmentId, record.Timestamp.Ticks, quality.Kind.ToString(), quality.Stage, quality.KnownCount);
}
