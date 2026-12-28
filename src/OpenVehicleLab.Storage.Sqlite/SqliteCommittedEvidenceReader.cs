using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// Single-use, bounded, consistent read-only SQLite evidence snapshot reader.
/// Holds a single Mode=ReadOnly connection and DEFERRED read transaction for the snapshot's lifetime
/// so header, clock segments, and keyset-paginated records all refer to the same point-in-time view.
/// </summary>
internal sealed class SqliteCommittedEvidenceReader : ICommittedEvidenceReader
{
    private readonly SqliteConnection _connection;
    private readonly SqliteTransaction _transaction;
    private readonly int _batchSize;
    private readonly Dictionary<int, long> _segmentStartById;
    private readonly SingleUseSourceGuard _guard = new();
    private int _disposed;

    private SqliteCommittedEvidenceReader(
        SqliteConnection connection,
        SqliteTransaction transaction,
        EvidenceSnapshotHeader header,
        int batchSize
    )
    {
        _connection = connection;
        _transaction = transaction;
        Header = header;
        _batchSize = batchSize;
        _segmentStartById = header.ClockSegments.ToDictionary(
            s => s.Segment.SegmentId,
            s => s.StartedAtAppend
        );
    }

    public EvidenceSnapshotHeader Header { get; }

    public static SqliteCommittedEvidenceReader OpenTerminalSnapshot(
        string dbPath,
        string sessionId,
        int batchSize
    )
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(batchSize, 0, nameof(batchSize));
        if (batchSize > EvidenceLimits.DefaultMaxRecords)
        {
            throw new ArgumentOutOfRangeException(
                nameof(batchSize),
                batchSize,
                $"Batch size must not exceed {EvidenceLimits.DefaultMaxRecords}."
            );
        }
        if (!File.Exists(dbPath))
        {
            throw new FileNotFoundException(
                $"Session database not found for '{sessionId}'.",
                dbPath
            );
        }

        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        SqliteConnection? conn = null;
        SqliteTransaction? tx = null;
        try
        {
            conn = new SqliteConnection(csb.ToString());
            conn.Open();
            SqliteSchema.ConfigureReadConnection(conn);
            tx = conn.BeginTransaction();
            ValidatedMetadataVersions versions =
                SqliteSessionIntegrityValidator.ValidateSupportedMetadata(conn, tx);
            SessionRow row = SqliteSessionIntegrityValidator.ReadAndValidateSessionRow(
                conn,
                tx,
                sessionId,
                versions.SchemaVersion
            );

            ImmutableArray<RegisteredClockSegment> segments =
                SqliteSessionIntegrityValidator.ReadAndValidateClockSegments(
                    conn,
                    tx,
                    row.CommitCursor
                );
            _ = SqliteSessionIntegrityValidator.ValidateAndSummarizeCommittedRecords(
                conn,
                tx,
                row,
                segments
            );

            // Reject valid non-terminal sessions only after structural, segment, and record prefix integrity pass (FR-6).
            if (
                row.RuntimeState
                    is not (RuntimeSessionState.Finalized or RuntimeSessionState.Faulted)
                || !row.OperationalOutcome.HasValue
            )
            {
                throw new InvalidOperationException(
                    $"Session '{sessionId}' is non-terminal (RuntimeState={row.RuntimeState}, Outcome={row.OperationalOutcome?.ToString() ?? "null"}). Only finalized or explicitly recovered sessions can be replayed or exported."
                );
            }

            var header = new EvidenceSnapshotHeader(
                row.SessionId,
                row.SchemaVersion,
                versions.CanonicalVersion,
                row.Provenance,
                row.CreatedUtc,
                row.RuntimeState,
                row.OperationalOutcome.Value,
                row.Completeness,
                row.CompletenessReasons,
                row.CommitCursor,
                segments
            );
            return new SqliteCommittedEvidenceReader(conn, tx, header, batchSize);
        }
        catch (SqliteException ex)
        {
            tx?.Dispose();
            conn?.Dispose();
            throw new InvalidDataException(
                $"Corrupt or unreadable SQLite session database for '{sessionId}': {ex.Message}",
                ex
            );
        }
        catch
        {
            tx?.Dispose();
            conn?.Dispose();
            throw;
        }
    }

    public IAsyncEnumerable<AssembledRecord> ReadRecordsAsync(
        CancellationToken cancellationToken = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        return ReadRecordsCoreAsync(cancellationToken, CancellationToken.None);
    }

    private async IAsyncEnumerable<AssembledRecord> ReadRecordsCoreAsync(
        CancellationToken readToken,
        [EnumeratorCancellation] CancellationToken enumeratorToken
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        _guard.AcquireForEnumeration();

        using CancellationTokenSource? linkedCts =
            readToken.CanBeCanceled && enumeratorToken.CanBeCanceled && readToken != enumeratorToken
                ? CancellationTokenSource.CreateLinkedTokenSource(readToken, enumeratorToken)
                : null;
        CancellationToken cancellationToken =
            linkedCts?.Token ?? (readToken.CanBeCanceled ? readToken : enumeratorToken);

        long previousIndex = 0;
        long expectedNextIndex = 1;
        long snapshotCursor = Header.CommitCursor;
        while (previousIndex < snapshotCursor)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var page = new List<AssembledRecord>(Math.Min(_batchSize, 1024));
            long pageRawBytes = 0;
            bool pageBudgetReached = false;
            try
            {
                using SqliteCommand cmd = _connection.CreateCommand();
                cmd.Transaction = _transaction;
                cmd.CommandText = """
                    SELECT append_index, kind, segment_id, ticks, channel, source_seq,
                           signal_id, availability, validity, unit, mantissa, scale_exponent,
                           format_id, LENGTH(raw_bytes), raw_bytes,
                           quality_kind, quality_stage, known_count, seq_start, seq_end
                    FROM records
                    WHERE append_index > @prev AND append_index <= @cursor
                    ORDER BY append_index ASC
                    LIMIT @limit;
                    """;
                cmd.Parameters.AddWithValue("@prev", previousIndex);
                cmd.Parameters.AddWithValue("@cursor", snapshotCursor);
                cmd.Parameters.AddWithValue("@limit", _batchSize);
                using SqliteDataReader r = cmd.ExecuteReader();
                while (r.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    long appendIndex = r.GetInt64(0);
                    if (appendIndex != expectedNextIndex)
                    {
                        throw new InvalidDataException(
                            $"Expected contiguous append_index {expectedNextIndex}, found {appendIndex}."
                        );
                    }

                    expectedNextIndex = checked(expectedNextIndex + 1);
                    previousIndex = appendIndex;
                    int rawKind = r.GetInt32(1);
                    if (
                        !Enum.IsDefined(typeof(RecordKind), (byte)rawKind)
                        || rawKind is < 1 or > 255
                    )
                    {
                        throw new InvalidDataException(
                            $"Invalid record kind {rawKind} at append_index {appendIndex}."
                        );
                    }

                    var kind = (RecordKind)(byte)rawKind;
                    int segId = r.GetInt32(2);
                    if (!_segmentStartById.TryGetValue(segId, out long startedAt))
                    {
                        throw new InvalidDataException(
                            $"Record {appendIndex} references unregistered clock segment {segId}."
                        );
                    }

                    if (appendIndex <= startedAt)
                    {
                        throw new InvalidDataException(
                            $"Record {appendIndex} references clock segment {segId} before its registration boundary ({startedAt})."
                        );
                    }

                    long ticks = r.GetInt64(3);
                    var ts = new ClockTimestamp(segId, ticks);
                    string? channel = r.IsDBNull(4) ? null : r.GetString(4);
                    long? sourceSeq = r.IsDBNull(5) ? null : r.GetInt64(5);
                    SampleMeasurement? sample = null;
                    OwnedBytes? raw = null;
                    QualityEvent? quality = null;
                    switch (kind)
                    {
                        case RecordKind.SyntheticSample:
                        {
                            if (r.IsDBNull(6) || r.IsDBNull(7) || r.IsDBNull(8))
                            {
                                throw new InvalidDataException(
                                    $"SyntheticSample at append_index {appendIndex} is missing required columns."
                                );
                            }

                            FixedPointValue? fp = null;
                            if (!r.IsDBNull(10) || !r.IsDBNull(11))
                            {
                                if (r.IsDBNull(10) || r.IsDBNull(11))
                                {
                                    throw new InvalidDataException(
                                        $"SyntheticSample at append_index {appendIndex} has partial fixed-point value."
                                    );
                                }

                                long expRaw = r.GetInt64(11);
                                if (
                                    expRaw < EvidenceLimits.MinScaleExponent
                                    || expRaw > EvidenceLimits.MaxScaleExponent
                                )
                                {
                                    throw new InvalidDataException(
                                        $"Fixed-point scale exponent {expRaw} out of range at append_index {appendIndex}."
                                    );
                                }

                                fp = new FixedPointValue(r.GetInt64(10), (sbyte)expRaw);
                            }

                            sample = new SampleMeasurement(
                                r.GetString(6),
                                ValidateByteEnum<CapabilityAvailability>(
                                    r.GetInt32(7),
                                    "availability",
                                    appendIndex
                                ),
                                ValidateByteEnum<SampleValidity>(
                                    r.GetInt32(8),
                                    "validity",
                                    appendIndex
                                ),
                                r.IsDBNull(9) ? null : r.GetString(9),
                                fp
                            );
                            break;
                        }

                        case RecordKind.RawBytes:
                        case RecordKind.EvidenceRecord:
                        {
                            if (r.IsDBNull(12) || r.IsDBNull(13) || r.IsDBNull(14))
                            {
                                throw new InvalidDataException(
                                    $"RawBytes at append_index {appendIndex} is missing format_id or raw_bytes."
                                );
                            }

                            // Check BLOB byte length BEFORE materializing byte[].
                            long blobLen = r.GetInt64(13);
                            if (blobLen < 0 || blobLen > EvidenceLimits.MaxRawPayloadBytes)
                            {
                                throw new InvalidDataException(
                                    $"RawBytes payload length ({blobLen} bytes) at append_index {appendIndex} exceeds maximum ({EvidenceLimits.MaxRawPayloadBytes} bytes)."
                                );
                            }

                            // Dynamic page pagination: if adding this valid record would exceed the per-page
                            // raw-byte budget and we already have records in this page, stop this page cleanly
                            // so the next keyset query resumes at this exact append_index without skipping records.
                            if (page.Count > 0 && pageRawBytes > EvidenceLimits.DefaultMaxTotalAdmittedBytes - blobLen)
                            {
                                previousIndex = appendIndex - 1;
                                expectedNextIndex = appendIndex;
                                pageBudgetReached = true;
                                break;
                            }

                            pageRawBytes = checked(pageRawBytes + blobLen);
                            byte[] rawBytes = (byte[])r.GetValue(14);
                            raw = OwnedBytes.CopyFrom(r.GetString(12), rawBytes);
                            break;
                        }

                        case RecordKind.QualityEvent:
                        {
                            if (r.IsDBNull(15) || r.IsDBNull(16))
                            {
                                throw new InvalidDataException(
                                    $"QualityEvent at append_index {appendIndex} is missing quality_kind or quality_stage."
                                );
                            }

                            quality = new QualityEvent(
                                ts,
                                ValidateByteEnum<QualityKind>(
                                    r.GetInt32(15),
                                    "quality_kind",
                                    appendIndex
                                ),
                                r.GetString(16),
                                r.IsDBNull(17) ? null : r.GetInt64(17),
                                channel,
                                sourceSeq,
                                r.IsDBNull(18) ? null : r.GetInt64(18),
                                r.IsDBNull(19) ? null : r.GetInt64(19)
                            );
                            break;
                        }

                        default:
                            throw new InvalidDataException(
                                $"Unsupported record kind '{kind}' at append_index {appendIndex}."
                            );
                    }

                    if (pageBudgetReached)
                    {
                        break;
                    }

                    page.Add(
                        new AssembledRecord(
                            appendIndex,
                            kind,
                            ts,
                            channel,
                            sourceSeq,
                            sample,
                            raw,
                            quality
                        )
                    );
                }
            }
            catch (SqliteException ex)
            {
                throw new InvalidDataException(
                    $"SQLite error while streaming committed records: {ex.Message}",
                    ex
                );
            }
            catch (ArgumentException ex)
            {
                throw new InvalidDataException(
                    $"Invalid persisted record invariant: {ex.Message}",
                    ex
                );
            }

            if (page.Count == 0)
            {
                throw new InvalidDataException(
                    $"Committed records ended prematurely at append_index {previousIndex}; expected {snapshotCursor}."
                );
            }

            foreach (AssembledRecord record in page)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return record;
            }

            await Task.Yield();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return ValueTask.CompletedTask;
        }

        _guard.MarkDisposed();
        _transaction.Dispose();
        _connection.Dispose();
        return ValueTask.CompletedTask;
    }

    private static TEnum ValidateByteEnum<TEnum>(int value, string columnName, long appendIndex)
        where TEnum : struct, Enum
    {
        if (value is < 0 or > 255)
        {
            throw new InvalidDataException(
                $"Invalid {columnName} enum value {value} at append_index {appendIndex}."
            );
        }

        TEnum parsed = (TEnum)(object)(byte)value;
        if (!Enum.IsDefined(parsed))
        {
            throw new InvalidDataException(
                $"Undefined {typeof(TEnum).Name} value {value} at append_index {appendIndex}."
            );
        }

        return parsed;
    }
}
