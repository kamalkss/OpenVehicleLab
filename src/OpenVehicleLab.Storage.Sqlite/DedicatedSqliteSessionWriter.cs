using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// Dedicated single-threaded SQLite writer owning its exclusive OS lock and sole SqliteConnection.
/// Executes all ADO.NET calls synchronously on its dedicated thread (Microsoft.Data.Sqlite async APIs are synchronous).
/// </summary>
internal sealed class DedicatedSqliteSessionWriter : ISessionWriter
{
    internal const int MaxQueuedOperations = 8;

    private readonly string _databasePath;
    private readonly long _logicalQuotaBytes;
    private readonly SessionLock _sessionLock;
    private readonly SqliteWriterFaultHook? _faultHook;
    private readonly TimeSpan _disposeJoinTimeout;
    private readonly BlockingCollection<Action> _workQueue = new(MaxQueuedOperations);
    private readonly Thread _workerThread;
    private readonly SqliteConnection _connection;
    private readonly TaskCompletionSource _lockReleased = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private RuntimeSessionState _state = RuntimeSessionState.Created;
    private long _committedCursor;
    private bool _hasPersistedLossEvent;
    private int _disposed;
    private int _resourcesReleased;

    public DedicatedSqliteSessionWriter(
        SessionInitRequest init,
        string databasePath,
        SessionLock sessionLock,
        SqliteWriterFaultHook? faultHook = null,
        TimeSpan? disposeJoinTimeout = null
    )
    {
        SessionId = init.SessionId;
        _databasePath = databasePath;
        _logicalQuotaBytes = init.Options.LogicalStorageQuotaBytes;
        _sessionLock = sessionLock;
        _faultHook = faultHook;
        _disposeJoinTimeout = disposeJoinTimeout ?? TimeSpan.FromSeconds(5);
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
        };
        _connection = new SqliteConnection(csb.ToString());
        var initDone = new TaskCompletionSource<string>(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _workerThread = new Thread(() => RunWorkerLoop(init, initDone))
        {
            Name = $"ovl-sqlite-writer-{init.SessionId}",
            IsBackground = true,
        };
        _workerThread.Start();
        EffectiveJournalMode = initDone.Task.GetAwaiter().GetResult();
    }

    public string SessionId { get; }
    public string EffectiveJournalMode { get; }
    public long CommittedCursor => Volatile.Read(ref _committedCursor);

    public ValueTask MarkRecordingAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ExecuteOnWorkerAsync(
                () =>
                {
                    if (_state != RuntimeSessionState.Created)
                    {
                        throw new InvalidOperationException(
                            $"Cannot transition session '{SessionId}' to Recording from state '{_state}'."
                        );
                    }

                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.CommandText = "UPDATE session SET runtime_state = @state WHERE id = @id;";
                    cmd.Parameters.AddWithValue("@state", (int)RuntimeSessionState.Recording);
                    cmd.Parameters.AddWithValue("@id", SessionId);
                    cmd.ExecuteNonQuery();
                    _state = RuntimeSessionState.Recording;
                    return true;
                },
                cancellationToken
            )
            .AsValueTask();
    }

    public ValueTask<CommitReceipt> AppendBatchAsync(
        EvidenceBatch batch,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(batch);
        cancellationToken.ThrowIfCancellationRequested();
        return new ValueTask<CommitReceipt>(
            ExecuteOnWorkerAsync(() => AppendBatchCore(batch), cancellationToken)
        );
    }

    public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cleanupToken)
    {
        ArgumentNullException.ThrowIfNull(finalization);
        cleanupToken.ThrowIfCancellationRequested();
        return ExecuteOnWorkerAsync(
                () =>
                {
                    if (_state is RuntimeSessionState.Finalized or RuntimeSessionState.Faulted)
                    {
                        throw new InvalidOperationException(
                            $"Session '{SessionId}' is already in terminal state '{_state}' and cannot be finalized again."
                        );
                    }

                    if (
                        finalization.Completeness == Core.Quality.CompletenessStatus.Complete
                        && _state != RuntimeSessionState.Recording
                    )
                    {
                        throw new InvalidOperationException(
                            $"Cannot finalize session '{SessionId}' as Complete from state '{_state}'; recording must have started."
                        );
                    }

                    ValidateFinalization(finalization, _hasPersistedLossEvent);
                    _faultHook?.Invoke(WriterFaultPoint.OnFinalization, null);
                    using SqliteTransaction tx = _connection.BeginTransaction();
                    using SqliteCommand cmd = _connection.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                    UPDATE session
                    SET runtime_state = @state,
                        operational_outcome = @outcome,
                        completeness = @completeness,
                        completeness_reasons = @reasons
                    WHERE id = @id;
                    """;
                    cmd.Parameters.AddWithValue("@state", (int)finalization.TerminalState);
                    cmd.Parameters.AddWithValue("@outcome", (int)finalization.OperationalOutcome);
                    cmd.Parameters.AddWithValue("@completeness", (int)finalization.Completeness);
                    cmd.Parameters.AddWithValue(
                        "@reasons",
                        JsonSerializer.Serialize(finalization.CompletenessReasons)
                    );
                    cmd.Parameters.AddWithValue("@id", SessionId);
                    cmd.ExecuteNonQuery();
                    tx.Commit();
                    _state = finalization.TerminalState;
                    return true;
                },
                cleanupToken
            )
            .AsValueTask();
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            _workQueue.CompleteAdding();
        }

        if (_workerThread.IsAlive)
        {
            bool exited = _workerThread.Join(_disposeJoinTimeout);
            if (!exited && _workerThread.IsAlive)
            {
                throw new SessionLockStillHeldException(
                    $"Dedicated SQLite session writer for '{SessionId}' did not stop within {_disposeJoinTimeout.TotalSeconds:0.#}s; exclusive session.lock remains owned by the active writer thread.",
                    _lockReleased.Task
                );
            }
        }

        // Owned resources (_connection, _workQueue, _sessionLock) are released exactly once
        // in RunWorkerLoop's finally block before the worker thread exits.
        return ValueTask.CompletedTask;
    }

    private void ReleaseOwnedResourcesOnce()
    {
        if (Interlocked.Exchange(ref _resourcesReleased, 1) != 0)
        {
            return;
        }

        try
        {
            try
            {
                _connection.Close();
                _connection.Dispose();
            }
            catch (Exception ex) when (ex is InvalidOperationException or SqliteException or ObjectDisposedException)
            {
                // Best-effort close when cleaning up an uninitialized or faulted connection.
            }
        }
        finally
        {
            try
            {
                _workQueue.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
            finally
            {
                _sessionLock.Dispose();
                _lockReleased.TrySetResult();
            }
        }
    }

    private void RunWorkerLoop(SessionInitRequest init, TaskCompletionSource<string> initDone)
    {
        try
        {
            _connection.Open();
            string journalMode = SqliteSchema.ConfigureWriteConnection(_connection);
            InitializeDatabase(init);
            initDone.SetResult(journalMode);
        }
        catch (Exception ex)
        {
            ReleaseOwnedResourcesOnce();
            initDone.SetException(ex);
            return;
        }

        try
        {
            foreach (Action work in _workQueue.GetConsumingEnumerable())
            {
                work();
            }
        }
        finally
        {
            ReleaseOwnedResourcesOnce();
        }
    }

    private void InitializeDatabase(SessionInitRequest init)
    {
        using SqliteTransaction tx = _connection.BeginTransaction();
        using (SqliteCommand ddl = _connection.CreateCommand())
        {
            ddl.Transaction = tx;
            ddl.CommandText = SqliteSchema.CreateTablesSql;
            ddl.ExecuteNonQuery();
        }

        InsertMetadata(tx, "schema_version", SqliteSchema.SupportedSchemaVersion);
        InsertMetadata(tx, "canonical_version", SqliteSchema.SupportedCanonicalVersion);
        using (SqliteCommand cmd = _connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO session (
                    id, schema_version, origin, acquisition_method, provenance_verification,
                    source_id, source_version, generator_id, generator_version,
                    scenario_id, scenario_version, scenario_content_hash, seed_u64,
                    created_utc, runtime_state, operational_outcome, completeness,
                    completeness_reasons, commit_cursor, settings_json
                ) VALUES (
                    @id, @schema_version, @origin, @acquisition_method, @provenance_verification,
                    @source_id, @source_version, @generator_id, @generator_version,
                    @scenario_id, @scenario_version, @scenario_content_hash, @seed_u64,
                    @created_utc, @runtime_state, NULL, @completeness,
                    @completeness_reasons, 0, @settings_json
                );
                """;
            cmd.Parameters.AddWithValue("@id", init.SessionId);
            cmd.Parameters.AddWithValue("@schema_version", init.SchemaVersion);
            cmd.Parameters.AddWithValue("@origin", (int)init.Provenance.Origin);
            cmd.Parameters.AddWithValue(
                "@acquisition_method",
                (int)init.Provenance.AcquisitionMethod
            );
            cmd.Parameters.AddWithValue(
                "@provenance_verification",
                (int)init.Provenance.Verification
            );
            cmd.Parameters.AddWithValue("@source_id", init.Provenance.SourceId);
            cmd.Parameters.AddWithValue("@source_version", init.Provenance.SourceVersion);
            cmd.Parameters.AddWithValue(
                "@generator_id",
                (object?)init.Provenance.GeneratorId ?? DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@generator_version",
                (object?)init.Provenance.GeneratorVersion ?? DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@scenario_id",
                (object?)init.Provenance.ScenarioId ?? DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@scenario_version",
                (object?)init.Provenance.ScenarioVersion ?? DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@scenario_content_hash",
                (object?)init.Provenance.ScenarioContentHash ?? DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@seed_u64",
                init.Provenance.Seed.HasValue
                    ? init.Provenance.Seed.Value.ToString(CultureInfo.InvariantCulture)
                    : DBNull.Value
            );
            cmd.Parameters.AddWithValue(
                "@created_utc",
                init.CreatedUtc.ToString("O", CultureInfo.InvariantCulture)
            );
            cmd.Parameters.AddWithValue("@runtime_state", (int)RuntimeSessionState.Created);
            cmd.Parameters.AddWithValue(
                "@completeness",
                (int)Core.Quality.CompletenessStatus.Incomplete
            );
            cmd.Parameters.AddWithValue("@completeness_reasons", "[]");
            cmd.Parameters.AddWithValue("@settings_json", JsonSerializer.Serialize(init.Options));
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }

    private void InsertMetadata(SqliteTransaction tx, string key, string value)
    {
        using SqliteCommand cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO metadata (key, value) VALUES (@k, @v);";
        cmd.Parameters.AddWithValue("@k", key);
        cmd.Parameters.AddWithValue("@v", value);
        cmd.ExecuteNonQuery();
    }

    private CommitReceipt AppendBatchCore(EvidenceBatch batch)
    {
        if (_state != RuntimeSessionState.Recording)
        {
            throw new InvalidOperationException(
                $"Cannot append batch to session '{SessionId}' in state '{_state}'. Session must be in Recording state."
            );
        }

        long authoritativeBytes = ComputeAuthoritativePayloadBytes(batch);
        CheckLogicalStorageQuota(Math.Max(authoritativeBytes, batch.EstimatedPayloadBytes));
        using SqliteTransaction tx = _connection.BeginTransaction();
        // 1. Validate expected previous commit cursor atomically inside transaction.
        long persistedCursor;
        using (SqliteCommand checkCmd = _connection.CreateCommand())
        {
            checkCmd.Transaction = tx;
            checkCmd.CommandText = "SELECT commit_cursor FROM session WHERE id = @id;";
            checkCmd.Parameters.AddWithValue("@id", SessionId);
            persistedCursor = Convert.ToInt64(
                checkCmd.ExecuteScalar(),
                CultureInfo.InvariantCulture
            );
        }

        if (persistedCursor != batch.ExpectedPreviousCursor)
        {
            throw new InvalidOperationException(
                $"Commit cursor mismatch: expected {batch.ExpectedPreviousCursor}, persisted is {persistedCursor}."
            );
        }

        // 2. Enforce the session metadata bound inside the same transaction.
        if (batch.NewClockSegments.Count > 0)
        {
            using SqliteCommand countCmd = _connection.CreateCommand();
            countCmd.Transaction = tx;
            countCmd.CommandText = "SELECT COUNT(*) FROM clock_segments;";
            long existingSegments = Convert.ToInt64(countCmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (existingSegments > EvidenceLimits.DefaultMaxClockSegments - (long)batch.NewClockSegments.Count)
            {
                throw new InvalidOperationException("Clock segment count exceeds the supported session limit.");
            }
        }

        foreach (RegisteredClockSegment reg in batch.NewClockSegments)
        {
            using SqliteCommand segCmd = _connection.CreateCommand();
            segCmd.Transaction = tx;
            segCmd.CommandText = """
                INSERT INTO clock_segments (
                    segment_id, source_id, clock_kind, tick_frequency_hz,
                    boot_id, resolution_ticks, mapping_uncertainty_ns, started_at_append
                ) VALUES (
                    @segment_id, @source_id, @clock_kind, @tick_frequency_hz,
                    @boot_id, @resolution_ticks, @mapping_uncertainty_ns, @started_at_append
                );
                """;
            segCmd.Parameters.AddWithValue("@segment_id", reg.Segment.SegmentId);
            segCmd.Parameters.AddWithValue("@source_id", reg.Segment.SourceId);
            segCmd.Parameters.AddWithValue("@clock_kind", reg.Segment.ClockKind);
            segCmd.Parameters.AddWithValue("@tick_frequency_hz", reg.Segment.TickFrequencyHz);
            segCmd.Parameters.AddWithValue("@boot_id", (object?)reg.Segment.BootId ?? DBNull.Value);
            segCmd.Parameters.AddWithValue(
                "@resolution_ticks",
                (object?)reg.Segment.ResolutionTicks ?? DBNull.Value
            );
            segCmd.Parameters.AddWithValue(
                "@mapping_uncertainty_ns",
                (object?)reg.Segment.MappingUncertaintyNs ?? DBNull.Value
            );
            segCmd.Parameters.AddWithValue("@started_at_append", reg.StartedAtAppend);
            segCmd.ExecuteNonQuery();
        }

        // 3. Insert records strictly (never INSERT OR IGNORE).
        long newCursor = persistedCursor;
        long firstAppend = persistedCursor;
        foreach (AssembledRecord rec in batch.Records)
        {
            long expectedNext = checked(newCursor + 1);
            if (rec.AppendIndex != expectedNext)
            {
                throw new InvalidOperationException(
                    $"Non-contiguous append index: expected {expectedNext}, received {rec.AppendIndex}."
                );
            }

            if (firstAppend == persistedCursor)
            {
                firstAppend = rec.AppendIndex;
            }

            using SqliteCommand recCmd = _connection.CreateCommand();
            recCmd.Transaction = tx;
            recCmd.CommandText = """
                INSERT INTO records (
                    append_index, kind, segment_id, ticks, channel, source_seq,
                    signal_id, availability, validity, unit, mantissa, scale_exponent,
                    format_id, raw_bytes,
                    quality_kind, quality_stage, known_count, seq_start, seq_end
                ) VALUES (
                    @append_index, @kind, @segment_id, @ticks, @channel, @source_seq,
                    @signal_id, @availability, @validity, @unit, @mantissa, @scale_exponent,
                    @format_id, @raw_bytes,
                    @quality_kind, @quality_stage, @known_count, @seq_start, @seq_end
                );
                """;
            recCmd.Parameters.AddWithValue("@append_index", rec.AppendIndex);
            recCmd.Parameters.AddWithValue("@kind", (int)rec.Kind);
            recCmd.Parameters.AddWithValue("@segment_id", rec.Timestamp.SegmentId);
            recCmd.Parameters.AddWithValue("@ticks", rec.Timestamp.Ticks);
            recCmd.Parameters.AddWithValue("@channel", (object?)rec.Channel ?? DBNull.Value);
            recCmd.Parameters.AddWithValue(
                "@source_seq",
                (object?)rec.SourceSequence ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@signal_id",
                (object?)rec.Sample?.SignalId ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@availability",
                rec.Sample is not null ? (int)rec.Sample.Availability : DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@validity",
                rec.Sample is not null ? (int)rec.Sample.Validity : DBNull.Value
            );
            recCmd.Parameters.AddWithValue("@unit", (object?)rec.Sample?.Unit ?? DBNull.Value);
            recCmd.Parameters.AddWithValue(
                "@mantissa",
                rec.Sample?.Value is not null ? rec.Sample.Value.Value.Mantissa : DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@scale_exponent",
                rec.Sample?.Value is not null
                    ? (int)rec.Sample.Value.Value.ScaleExponent
                    : DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@format_id",
                (object?)rec.RawPayload?.FormatId ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@raw_bytes",
                rec.RawPayload is not null ? rec.RawPayload.AsSpan().ToArray() : DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@quality_kind",
                rec.Quality is not null ? (int)rec.Quality.Kind : DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@quality_stage",
                (object?)rec.Quality?.Stage ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@known_count",
                (object?)rec.Quality?.KnownCount ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@seq_start",
                (object?)rec.Quality?.SequenceStart ?? DBNull.Value
            );
            recCmd.Parameters.AddWithValue(
                "@seq_end",
                (object?)rec.Quality?.SequenceEnd ?? DBNull.Value
            );
            recCmd.ExecuteNonQuery();
            newCursor = rec.AppendIndex;
        }

        _faultHook?.Invoke(WriterFaultPoint.BeforeCursorUpdate, batch);
        // 4. Advance commit_cursor inside the SAME transaction.
        using (SqliteCommand updCmd = _connection.CreateCommand())
        {
            updCmd.Transaction = tx;
            updCmd.CommandText = "UPDATE session SET commit_cursor = @cursor WHERE id = @id;";
            updCmd.Parameters.AddWithValue("@cursor", newCursor);
            updCmd.Parameters.AddWithValue("@id", SessionId);
            updCmd.ExecuteNonQuery();
        }

        _faultHook?.Invoke(WriterFaultPoint.AfterCursorUpdateBeforeCommit, batch);
        // 5. Commit atomically.
        tx.Commit();
        Volatile.Write(ref _committedCursor, newCursor);
        foreach (AssembledRecord rec in batch.Records)
        {
            if (
                rec.Kind == RecordKind.QualityEvent
                && rec.Quality is not null
                && SessionIntegrityRules.IsLossQualityKind(rec.Quality.Kind)
            )
            {
                _hasPersistedLossEvent = true;
                break;
            }
        }

        _faultHook?.Invoke(WriterFaultPoint.AfterCommitBeforeAck, batch);
        return new CommitReceipt(
            persistedCursor,
            batch.Records.Count > 0 ? firstAppend : persistedCursor,
            newCursor,
            batch.Records.Count
        );
    }

    // F-R2 accounting constants (measured, see docs/implementation/BATCH-03A/07_RESOURCE_AND_DIAGNOSTIC_CORRECTNESS.md).
    // Fixed per-row cost of the integer columns, the rowid and the ix_records_segment_ticks index entry.
    private const long RecordRowOverheadBytes = 96;

    // Fixed per-segment cost of the integer columns and the clock_segments row header.
    private const long ClockSegmentRowOverheadBytes = 64;

    /// <summary>
    /// Logical (not page-exact) bytes a batch adds: payload and every stored string plus a fixed per-row/segment overhead.
    /// The actual file also grows in whole-page steps and by WAL checkpoint jumps; those are bounded and documented rather
    /// than predicted, so this remains a soft application quota, not an OS filesystem reservation.
    /// </summary>
    private static long ComputeAuthoritativePayloadBytes(EvidenceBatch batch)
    {
        long total = 0;
        foreach (RegisteredClockSegment reg in batch.NewClockSegments)
        {
            total = checked(
                total
                + ClockSegmentRowOverheadBytes
                + Encoding.UTF8.GetByteCount(reg.Segment.SourceId)
                + Encoding.UTF8.GetByteCount(reg.Segment.ClockKind)
                + Encoding.UTF8.GetByteCount(reg.Segment.BootId ?? string.Empty)
            );
        }

        foreach (AssembledRecord rec in batch.Records)
        {
            long recBytes = RecordRowOverheadBytes + Encoding.UTF8.GetByteCount(rec.Channel ?? string.Empty);
            recBytes += rec.Kind switch
            {
                RecordKind.RawBytes or RecordKind.EvidenceRecord =>
                    (rec.RawPayload?.Length ?? 0)
                    + Encoding.UTF8.GetByteCount(rec.RawPayload?.FormatId ?? string.Empty),
                RecordKind.SyntheticSample =>
                    Encoding.UTF8.GetByteCount(rec.Sample?.SignalId ?? string.Empty)
                    + Encoding.UTF8.GetByteCount(rec.Sample?.Unit ?? string.Empty)
                    + 16L,
                RecordKind.QualityEvent =>
                    Encoding.UTF8.GetByteCount(rec.Quality?.Stage ?? string.Empty) + 32L,
                _ => 0L,
            };
            total = checked(total + recBytes);
        }

        return total;
    }

    private void CheckLogicalStorageQuota(long incomingBytes)
    {
        long dbBytes = FileLengthOrZero(_databasePath);
        long walBytes = FileLengthOrZero(_databasePath + "-wal");
        long shmBytes = FileLengthOrZero(_databasePath + "-shm");
        long total = checked(dbBytes + walBytes + shmBytes + incomingBytes);
        if (total > _logicalQuotaBytes)
        {
            throw new IOException(
                $"Logical storage quota exceeded: {total} bytes (DB={dbBytes}, WAL={walBytes}, SHM={shmBytes}, batch={incomingBytes}) > quota {_logicalQuotaBytes} bytes."
            );
        }
    }

    private static long FileLengthOrZero(string path) =>
        File.Exists(path) ? new FileInfo(path).Length : 0;

    private static void ValidateFinalization(
        SessionFinalization finalization,
        bool hasPersistedLossEvent
    )
    {
        if (
            finalization.TerminalState
            is not (RuntimeSessionState.Finalized or RuntimeSessionState.Faulted)
        )
        {
            throw new ArgumentException(
                $"Finalization terminal state must be Finalized or Faulted (received '{finalization.TerminalState}').",
                nameof(finalization)
            );
        }

        if (!Enum.IsDefined(finalization.OperationalOutcome))
        {
            throw new ArgumentOutOfRangeException(
                nameof(finalization),
                "Undefined OperationalOutcome."
            );
        }

        if (!Enum.IsDefined(finalization.Completeness))
        {
            throw new ArgumentOutOfRangeException(
                nameof(finalization),
                "Undefined CompletenessStatus."
            );
        }

        if (
            !SessionIntegrityRules.TryValidateCompletenessReasons(
                finalization.CompletenessReasons,
                out string? reasonViolation
            )
        )
        {
            throw new ArgumentException(reasonViolation, nameof(finalization));
        }

        if (
            !SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                finalization.TerminalState,
                finalization.OperationalOutcome,
                finalization.Completeness,
                finalization.CompletenessReasons,
                hasPersistedLossEvent,
                out string? lifecycleViolation
            )
        )
        {
            throw new InvalidOperationException(lifecycleViolation);
        }
    }

    private Task<T> ExecuteOnWorkerAsync<T>(Func<T> func, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool added = _workQueue.TryAdd(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                tcs.TrySetCanceled(cancellationToken);
                return;
            }

            try
            {
                tcs.SetResult(func());
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });

        if (!added)
        {
            throw new InvalidOperationException(
                $"Writer submission queue is full (capacity={MaxQueuedOperations}); ISessionWriter supports bounded serialized operations."
            );
        }

        return tcs.Task;
    }
}
