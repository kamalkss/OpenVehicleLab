using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// Per-session SQLite evidence store, read-only inspector, bounded terminal snapshot reader, and exclusive-lock crash recovery service.
/// </summary>
public sealed class SqliteSessionStore
    : ISessionStore,
        ISessionInspector,
        ISessionReader,
        ISessionRecovery
{
    private readonly string _workspaceRoot;
    private readonly SqliteWriterFaultHook? _faultHook;

    public SqliteSessionStore(string workspaceRoot)
        : this(workspaceRoot, faultHook: null) { }

    internal SqliteSessionStore(string workspaceRoot, SqliteWriterFaultHook? faultHook)
    {
        _workspaceRoot = WorkspacePaths.ValidateWorkspaceRoot(workspaceRoot);
        _faultHook = faultHook;
    }

    public ValueTask<ISessionWriter> CreateSessionAsync(
        SessionInitRequest request,
        CancellationToken cancellationToken
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        string sessionDir = WorkspacePaths.GetSessionDirectory(_workspaceRoot, request.SessionId);
        string dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, request.SessionId);
        string lockPath = WorkspacePaths.GetLockPath(_workspaceRoot, request.SessionId);
        if (File.Exists(dbPath))
        {
            throw new IOException(
                $"Session database already exists for '{request.SessionId}'; refusing to overwrite."
            );
        }

        Directory.CreateDirectory(sessionDir);
        if (!SessionLock.TryAcquire(lockPath, out SessionLock? sessionLock) || sessionLock is null)
        {
            throw new IOException(
                $"Cannot acquire exclusive writer lock for session '{request.SessionId}'."
            );
        }

        try
        {
            // Re-check under the exclusive session lock to prevent TOCTOU overwrite races.
            if (File.Exists(dbPath))
            {
                throw new IOException(
                    $"Session database already exists for '{request.SessionId}'; refusing to overwrite."
                );
            }

            ISessionWriter writer = new DedicatedSqliteSessionWriter(
                request,
                dbPath,
                sessionLock,
                _faultHook
            );
            return ValueTask.FromResult(writer);
        }
        catch
        {
            sessionLock.Dispose();
            throw;
        }
    }

    /// <summary>
    /// What a recording says about itself, without reading or checking its records. Use <see cref="InspectAsync"/> before
    /// saying anything about the content.
    /// </summary>
    public RecordingLabel ReadLabel(string sessionId)
    {
        string dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, sessionId);
        if (!File.Exists(dbPath))
        {
            throw new FileNotFoundException($"Session database not found for '{sessionId}'.", dbPath);
        }

        var csb = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
        try
        {
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            SqliteSchema.ConfigureReadConnection(conn);
            using SqliteTransaction tx = conn.BeginTransaction();
            ValidatedMetadataVersions versions = SqliteSessionIntegrityValidator.ValidateSupportedMetadata(conn, tx);
            SessionRow row = SqliteSessionIntegrityValidator.ReadAndValidateSessionRow(conn, tx, sessionId, versions.SchemaVersion);
            return new RecordingLabel(row.SessionId, row.Provenance, row.CreatedUtc, row.RuntimeState);
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException($"Corrupt or unreadable SQLite session database for '{sessionId}': {ex.Message}", ex);
        }
    }

    public ValueTask<SessionInspectionSnapshot> InspectAsync(
        string sessionId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, sessionId);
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
        try
        {
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            SqliteSchema.ConfigureReadConnection(conn);
            using SqliteTransaction tx = conn.BeginTransaction();
            ValidatedMetadataVersions versions =
                SqliteSessionIntegrityValidator.ValidateSupportedMetadata(conn, tx);
            string journalMode = QueryJournalMode(conn, tx);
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
            CommittedEvidenceSummary summary =
                SqliteSessionIntegrityValidator.ValidateAndSummarizeCommittedRecords(
                    conn,
                    tx,
                    row,
                    segments
                );

            return ValueTask.FromResult(
                new SessionInspectionSnapshot(
                    row.SessionId,
                    row.SchemaVersion,
                    row.Provenance,
                    row.CreatedUtc,
                    row.RuntimeState,
                    row.OperationalOutcome,
                    row.Completeness,
                    row.CompletenessReasons,
                    row.CommitCursor,
                    summary.ObservationCount,
                    summary.QualityEventCount,
                    summary.ClockSegmentCount,
                    summary.KnownLostCount,
                    summary.HasUnknownLoss,
                    journalMode
                )
            );
        }
        catch (SqliteException ex)
        {
            throw new InvalidDataException(
                $"Corrupt or unreadable SQLite session database for '{sessionId}': {ex.Message}",
                ex
            );
        }
    }

    public async ValueTask<AssembledEvidenceSession> ReadCommittedSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using ICommittedEvidenceReader reader = await OpenTerminalSnapshotAsync(
            sessionId,
            readBatchSize: 256,
            cancellationToken
        ).ConfigureAwait(false);

        EvidenceSnapshotHeader header = reader.Header;
        if (header.CommitCursor > EvidenceLimits.DefaultMaxRecords)
        {
            throw new InvalidOperationException(
                $"Session '{sessionId}' has {header.CommitCursor} committed records, exceeding bounded in-memory materialization limit ({EvidenceLimits.DefaultMaxRecords}). Use OpenTerminalSnapshotAsync for streaming replay."
            );
        }

        var records = ImmutableArray.CreateBuilder<AssembledRecord>((int)header.CommitCursor);
        long rawPayloadBytes = 0;
        await foreach (AssembledRecord record in reader.ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            rawPayloadBytes = checked(rawPayloadBytes + (record.RawPayload?.Length ?? 0));
            if (rawPayloadBytes > EvidenceLimits.DefaultMaxTotalAdmittedBytes)
            {
                throw new InvalidOperationException("Session exceeds the bounded in-memory raw payload budget. Use OpenTerminalSnapshotAsync for streaming replay.");
            }

            records.Add(record);
        }

        Guid runtimeGuid = Guid.TryParse(header.SessionId, out Guid parsed) ? parsed : Guid.Empty;
        return new AssembledEvidenceSession(
            runtimeGuid,
            header.CreatedUtc,
            header.SchemaVersion,
            header.Provenance,
            header.ClockSegments,
            records.ToImmutable(),
            header.CommitCursor,
            header.OperationalOutcome,
            header.Completeness,
            header.CompletenessReasons
        );
    }

    private static readonly TimeSpan DyingWriterWait = TimeSpan.FromSeconds(5);

    public async ValueTask<SessionRecoveryOutcome> RecoverAsync(
        string sessionId,
        CancellationToken cancellationToken = default
    )
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            bool mayRetry = waited.Elapsed < DyingWriterWait;
            try
            {
                return RecoverOnce(sessionId, mayRetry, cancellationToken);
            }
            catch (SqliteException ex) when (mayRetry && IsStillHeldByADyingWriter(ex))
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // A process that is being torn down can release the session lock while the shared memory of its database is still
    // mapped. Windows then refuses to reset that file (SQLITE_IOERR_TRUNCATE) until the process is gone.
    private static bool IsStillHeldByADyingWriter(Exception ex) => ex is SqliteException { SqliteExtendedErrorCode: 1546 };

    private SessionRecoveryOutcome RecoverOnce(string sessionId, bool mayRetry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, sessionId);
        string lockPath = WorkspacePaths.GetLockPath(_workspaceRoot, sessionId);
        if (!File.Exists(dbPath))
        {
            throw new FileNotFoundException(
                $"Session database not found for '{sessionId}'.",
                dbPath
            );
        }

        // Must establish exclusive OS lock BEFORE mutating or classifying as Crashed.
        if (
            !SessionLock.TryAcquire(lockPath, out SessionLock? recoveryLock) || recoveryLock is null
        )
        {
            return new SessionRecoveryOutcome(
                sessionId,
                SessionRecoveryStatus.ActiveWriterDetected,
                0,
                "Active writer holds exclusive session lock; refusing to recover live recording."
            );
        }

        using (recoveryLock)
        {
            try
            {
                // Phase 1: Strictly read-only preflight under exclusive lock so unsupported schemas
                // and already-terminal sessions are NEVER mutated (not even by PRAGMA journal_mode = WAL).
                SessionRow preflightRow;
                var readCsb = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                };
                using (var readConn = new SqliteConnection(readCsb.ToString()))
                {
                    readConn.Open();
                    SqliteSchema.ConfigureReadConnection(readConn);
                    using SqliteTransaction readTx = readConn.BeginTransaction();
                    ValidatedMetadataVersions preflightVersions =
                        SqliteSessionIntegrityValidator.ValidateSupportedMetadata(
                            readConn,
                            readTx
                        );
                    preflightRow = SqliteSessionIntegrityValidator.ReadAndValidateSessionRow(
                        readConn,
                        readTx,
                        sessionId,
                        preflightVersions.SchemaVersion
                    );
                    ImmutableArray<RegisteredClockSegment> preflightSegments =
                        SqliteSessionIntegrityValidator.ReadAndValidateClockSegments(
                            readConn,
                            readTx,
                            preflightRow.CommitCursor
                        );
                    _ = SqliteSessionIntegrityValidator.ValidateAndSummarizeCommittedRecords(
                        readConn,
                        readTx,
                        preflightRow,
                        preflightSegments
                    );
                }

                if (preflightRow.RuntimeState == RuntimeSessionState.Finalized)
                {
                    return new SessionRecoveryOutcome(
                        sessionId,
                        SessionRecoveryStatus.AlreadyFinalized,
                        preflightRow.CommitCursor,
                        "Session is already finalized; left untouched."
                    );
                }

                if (
                    preflightRow.RuntimeState == RuntimeSessionState.Faulted
                    && preflightRow.OperationalOutcome.HasValue
                )
                {
                    SessionRecoveryStatus terminalStatus =
                        preflightRow.OperationalOutcome.Value == OperationalOutcome.Crashed
                            ? SessionRecoveryStatus.RecoveredAsCrashed
                            : SessionRecoveryStatus.AlreadyFinalized;
                    string detail =
                        preflightRow.OperationalOutcome.Value == OperationalOutcome.Crashed
                            ? "Session was already recovered as Crashed/Incomplete."
                            : $"Session was already finalized in terminal Faulted/{preflightRow.OperationalOutcome.Value} state; left untouched.";
                    return new SessionRecoveryOutcome(
                        sessionId,
                        terminalStatus,
                        preflightRow.CommitCursor,
                        detail
                    );
                }

                // Phase 2: Transition abandoned non-terminal session to Faulted / Crashed / Incomplete.
                var writeCsb = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadWrite,
                    Pooling = false,
                };
                using var conn = new SqliteConnection(writeCsb.ToString());
                conn.Open();
                SqliteSchema.ConfigureWriteConnection(conn);
                using SqliteTransaction tx = conn.BeginTransaction();
                ValidatedMetadataVersions writeVersions =
                    SqliteSessionIntegrityValidator.ValidateSupportedMetadata(conn, tx);
                SessionRow row = SqliteSessionIntegrityValidator.ReadAndValidateSessionRow(
                    conn,
                    tx,
                    sessionId,
                    writeVersions.SchemaVersion
                );
                var updatedReasons = new SortedSet<string>(
                    row.CompletenessReasons,
                    StringComparer.Ordinal
                )
                {
                    "UncleanShutdown",
                    "UnknownTail",
                };
                using (SqliteCommand upd = conn.CreateCommand())
                {
                    upd.Transaction = tx;
                    upd.CommandText = """
                        UPDATE session
                        SET runtime_state = @state,
                            operational_outcome = @outcome,
                            completeness = @completeness,
                            completeness_reasons = @reasons
                        WHERE id = @id;
                        """;
                    upd.Parameters.AddWithValue("@state", (int)RuntimeSessionState.Faulted);
                    upd.Parameters.AddWithValue("@outcome", (int)OperationalOutcome.Crashed);
                    upd.Parameters.AddWithValue(
                        "@completeness",
                        (int)CompletenessStatus.Incomplete
                    );
                    upd.Parameters.AddWithValue(
                        "@reasons",
                        JsonSerializer.Serialize(updatedReasons.ToArray())
                    );
                    upd.Parameters.AddWithValue("@id", sessionId);
                    upd.ExecuteNonQuery();
                }

                tx.Commit();
                return new SessionRecoveryOutcome(
                    sessionId,
                    SessionRecoveryStatus.RecoveredAsCrashed,
                    row.CommitCursor,
                    $"Recovered abandoned session at committed cursor {row.CommitCursor} as Crashed/Incomplete(UncleanShutdown, UnknownTail)."
                );
            }
            catch (Exception ex)
                when (ex
                        is SqliteException
                            or InvalidDataException
                            or InvalidOperationException
                            or FormatException
                    && !(mayRetry && IsStillHeldByADyingWriter(ex))
                )
            {
                return new SessionRecoveryOutcome(
                    sessionId,
                    SessionRecoveryStatus.CorruptOrUnsupported,
                    0,
                    ex.Message
                );
            }
        }
    }

    private static string QueryJournalMode(SqliteConnection conn, SqliteTransaction tx)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "PRAGMA journal_mode;";
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    public ValueTask<ICommittedEvidenceReader> OpenTerminalSnapshotAsync(
        string sessionId,
        int readBatchSize = 256,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        string dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, sessionId);
        ICommittedEvidenceReader reader = SqliteCommittedEvidenceReader.OpenTerminalSnapshot(
            dbPath,
            sessionId,
            readBatchSize
        );
        return ValueTask.FromResult(reader);
    }
}
