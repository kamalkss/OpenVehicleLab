using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class InspectionIntegrityAndParityTests
{
    private static readonly string CliAssemblyPath = ResolveCliAssemblyPath();

    [TestCase(ScenarioCatalog.CleanWarmupId, true)]
    [TestCase(ScenarioCatalog.CleanWarmup5MinId, true)]
    [TestCase(ScenarioCatalog.QualityAndAbsenceId, true)]
    [TestCase(ScenarioCatalog.DisruptionAndResetId, false)]
    [TestCase(ScenarioCatalog.ObdDiagnosticDemoId, true)]
    public async Task OracleInspectReplayAndCliAgreeOnAllValidScenarios(
        string scenarioId,
        bool expectComplete
    )
    {
        using var workspace = new TempWorkspace($"ovl-parity-{scenarioId}");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = $"valid-{scenarioId}";

        await using (IObservationSource source = ScenarioCatalog.CreateObservationSource(scenarioId, 42UL))
        {
            RecordingResult rec = await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                sessionId
            );
            Assert.That(rec.FinalizationConfirmed, Is.True);
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        OracleIntegrityReport oracle = IndependentStorageIntegrityOracle.Verify(dbPath, sessionId);
        Assert.That(oracle.IsValid, Is.True, oracle.Violation);

        SessionInspectionSnapshot snapshot = await store.InspectAsync(sessionId);
        Assert.That(snapshot.CommitCursor, Is.EqualTo(oracle.CommitCursor));
        Assert.That(snapshot.ObservationCount, Is.EqualTo(oracle.ObservationCount));
        Assert.That(snapshot.QualityEventCount, Is.EqualTo(oracle.QualityEventCount));
        Assert.That(snapshot.ClockSegmentCount, Is.EqualTo(oracle.ClockSegmentCount));
        Assert.That(snapshot.KnownLostCount, Is.EqualTo(oracle.KnownLostCount));
        Assert.That(snapshot.HasUnknownLoss, Is.EqualTo(oracle.HasUnknownLoss));

        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId);
        ReplaySummary replay = await ReplayEngine.ReplayAsync(reader);
        Assert.That(replay.CommitCursor, Is.EqualTo(snapshot.CommitCursor));
        Assert.That(replay.ObservationCount, Is.EqualTo(snapshot.ObservationCount));
        Assert.That(replay.QualityEventCount, Is.EqualTo(snapshot.QualityEventCount));
        Assert.That(replay.Completeness, Is.EqualTo(snapshot.Completeness));

        (int inspExit, _, string inspErr) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            sessionId,
            "--require-complete"
        );
        Assert.That(inspExit, Is.EqualTo(expectComplete ? 0 : 5), inspErr);
    }

    [Test]
    public async Task EmptyValidCompleteAndFaultedTerminalSessionsPassInspectionAndReplay()
    {
        using var workspace = new TempWorkspace("ovl-empty-valid");
        var store = new SqliteSessionStore(workspace.RootPath);

        // Complete empty session (cursor = 0)
        var initComplete = new SessionInitRequest(
            "empty-complete",
            "1.0",
            TestProvenanceFactory.CreateSynthetic("empty-complete"),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (ISessionWriter w1 = await store.CreateSessionAsync(initComplete, CancellationToken.None))
        {
            await w1.MarkRecordingAsync(CancellationToken.None);
            await w1.FinalizeAsync(
                new SessionFinalization(
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.StoppedNormally,
                    CompletenessStatus.Complete,
                    []
                ),
                CancellationToken.None
            );
        }

        // Faulted empty session (cursor = 0)
        var initFaulted = new SessionInitRequest(
            "empty-faulted",
            "1.0",
            TestProvenanceFactory.CreateSynthetic("empty-faulted"),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (ISessionWriter w2 = await store.CreateSessionAsync(initFaulted, CancellationToken.None))
        {
            await w2.FinalizeAsync(
                new SessionFinalization(
                    RuntimeSessionState.Faulted,
                    OperationalOutcome.Faulted,
                    CompletenessStatus.Incomplete,
                    ["SourceFault"]
                ),
                CancellationToken.None
            );
        }

        foreach (string id in new[] { "empty-complete", "empty-faulted" })
        {
            string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, id);
            OracleIntegrityReport oracle = IndependentStorageIntegrityOracle.Verify(dbPath, id);
            Assert.That(oracle.IsValid, Is.True, oracle.Violation);

            SessionInspectionSnapshot snap = await store.InspectAsync(id);
            Assert.That(snap.CommitCursor, Is.Zero);
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(id);
            ReplaySummary summary = await ReplayEngine.ReplayAsync(reader);
            Assert.That(summary.CommitCursor, Is.Zero);
        }
    }

    [Test]
    public async Task ValidNonTerminalSessionInspectsCleanlyAndReplayExitsSeven()
    {
        using var workspace = new TempWorkspace("ovl-valid-nonterm");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = "active-nonterm";
        var init = new SessionInitRequest(
            sessionId,
            "1.0",
            TestProvenanceFactory.CreateSynthetic("active-nonterm"),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );

        await using ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);
        var seg = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 0
        );
        var rec = new AssembledRecord(
            1,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 100),
            "sim/ch",
            1,
            null,
            OwnedBytes.CopyFrom("raw-v1", [0x01, 0x02]),
            null
        );
        await writer.AppendBatchAsync(new EvidenceBatch(0, [seg], [rec], 64), CancellationToken.None);

        SessionInspectionSnapshot snap = await store.InspectAsync(sessionId);
        Assert.That(snap.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));
        Assert.That(snap.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snap.CommitCursor, Is.EqualTo(1L));

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await store.OpenTerminalSnapshotAsync(sessionId)
        );

        (int repExit, _, string repErr) = RunCli(
            "replay",
            "--workspace",
            workspace.RootPath,
            "--session",
            sessionId,
            "--digest"
        );
        Assert.That(repExit, Is.EqualTo(7), repErr);
    }

    [Test]
    [Category("Slow")]
    public async Task AuditFs1ExactReproductionDeletedRecordInObdDemoFailsInspectAndReplay()
    {
        using var workspace = new TempWorkspace("ovl-fs1-exact");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = "obd-damaged-fs1";

        await using (
            IObservationSource source = ScenarioCatalog.CreateObservationSource(
                ScenarioCatalog.ObdDiagnosticDemoId,
                42UL
            )
        )
        {
            RecordingResult rec = await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                sessionId
            );
            Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        MutateSqlite(dbPath, conn =>
        {
            ExecuteNonQuery(conn, "DELETE FROM records WHERE append_index = 2;");
        });

        await AssertTerminalCorruptionRejectedWithoutMutationAsync(workspace.RootPath, store, sessionId, dbPath);
    }

    [TestCaseSource(nameof(TerminalCorruptionCases))]
    [Category("Slow")]
    public async Task TerminalCorruptAndContradictoryDatabasesAreRejectedWithoutMutation(
        string caseName,
        Action<SqliteConnection> mutate
    )
    {
        using var workspace = new TempWorkspace($"ovl-corrupt-{caseName}");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = $"case-{caseName}";

        await using (
            DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
                ScenarioCatalog.CleanWarmupId,
                42UL
            )
        )
        {
            RecordingResult rec = await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                sessionId
            );
            Assert.That(rec.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        MutateSqlite(dbPath, mutate);

        await AssertTerminalCorruptionRejectedWithoutMutationAsync(workspace.RootPath, store, sessionId, dbPath);
    }

    [TestCaseSource(nameof(AbandonedCorruptionCases))]
    public async Task AbandonedUnsupportedOrDamagedDatabasesAreRejectedByInspectAndRecoveryWithoutMutation(
        string caseName,
        Action<SqliteConnection> mutate
    )
    {
        using var workspace = new TempWorkspace($"ovl-fs2-{caseName}");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = $"abandoned-{caseName}";

        var init = new SessionInitRequest(
            sessionId,
            "1.0",
            TestProvenanceFactory.CreateSynthetic(sessionId),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None))
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
            var seg = new RegisteredClockSegment(
                new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
                StartedAtAppend: 0
            );
            var records = Enumerable
                .Range(1, 3)
                .Select(i => new AssembledRecord(
                    i,
                    RecordKind.RawBytes,
                    new ClockTimestamp(1, i * 100),
                    "sim/ch",
                    i,
                    null,
                    OwnedBytes.CopyFrom("raw-v1", [(byte)i, 0xAA]),
                    null
                ))
                .ToArray();
            await writer.AppendBatchAsync(new EvidenceBatch(0, [seg], records, 128), CancellationToken.None);
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        MutateSqlite(dbPath, mutate);

        byte[] beforeHash = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        OracleIntegrityReport oracle = IndependentStorageIntegrityOracle.Verify(dbPath, sessionId);
        Assert.That(oracle.IsValid, Is.False, $"Oracle unexpectedly accepted '{caseName}'.");

        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(sessionId));
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.OpenTerminalSnapshotAsync(sessionId));

        (int inspExit, _, string inspErr) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            sessionId
        );
        Assert.That(inspExit, Is.EqualTo(6), inspErr);
        Assert.That(inspErr, Does.Not.Contain("Exception:"));

        (int replayExit, _, string replayErr) = RunCli(
            "replay",
            "--workspace",
            workspace.RootPath,
            "--session",
            sessionId,
            "--digest"
        );
        Assert.That(replayExit, Is.EqualTo(6), replayErr);
        Assert.That(replayErr, Does.Not.Contain("Exception:"));

        SessionRecoveryOutcome recovery = await store.RecoverAsync(sessionId);
        Assert.That(recovery.Status, Is.EqualTo(SessionRecoveryStatus.CorruptOrUnsupported));

        byte[] afterHash = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        Assert.That(afterHash, Is.EqualTo(beforeHash), $"Database mutated during rejected inspection/recovery for '{caseName}'.");
    }

    [Test]
    public async Task ConcurrentInspectPollingDuringActiveWalRecordingRemainsConsistent()
    {
        using var workspace = new TempWorkspace("ovl-concurrent-inspect");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = "concurrent-wal-01";
        var init = new SessionInitRequest(
            sessionId,
            "1.0",
            TestProvenanceFactory.CreateSynthetic(sessionId),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );

        await using ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);
        var seg = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 0
        );

        using var startInspect = new ManualResetEventSlim(false);
        using var stopInspect = new CancellationTokenSource();
        long maxObservedCursor = 0;

        Task inspectorTask = Task.Run(async () =>
        {
            startInspect.Wait(TimeSpan.FromSeconds(5));
            while (!stopInspect.IsCancellationRequested)
            {
                SessionInspectionSnapshot snap = await store.InspectAsync(sessionId);
                Assert.That(snap.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording).Or.EqualTo(RuntimeSessionState.Finalized));
                Assert.That(snap.ObservationCount + snap.QualityEventCount, Is.EqualTo(snap.CommitCursor));
                Assert.That(snap.CommitCursor, Is.GreaterThanOrEqualTo(maxObservedCursor));
                maxObservedCursor = snap.CommitCursor;
            }
        });

        try
        {
            long cursor = 0;
            startInspect.Set();
            for (int batch = 0; batch < 25; batch++)
            {
                var records = new List<AssembledRecord>(10);
                for (int i = 0; i < 10; i++)
                {
                    long idx = cursor + i + 1;
                    records.Add(
                        new AssembledRecord(
                            idx,
                            RecordKind.RawBytes,
                            new ClockTimestamp(1, idx * 100),
                            "sim/ch",
                            idx,
                            null,
                            OwnedBytes.CopyFrom("raw-v1", [0x01, 0x02]),
                            null
                        )
                    );
                }

                await writer.AppendBatchAsync(
                    new EvidenceBatch(cursor, batch == 0 ? [seg] : [], records, 256),
                    CancellationToken.None
                );
                cursor += 10;
            }

            await writer.FinalizeAsync(
                new SessionFinalization(
                    RuntimeSessionState.Finalized,
                    OperationalOutcome.StoppedNormally,
                    CompletenessStatus.Complete,
                    []
                ),
                CancellationToken.None
            );
        }
        finally
        {
            await stopInspect.CancelAsync();
            await inspectorTask;
        }

        SessionInspectionSnapshot finalSnap = await store.InspectAsync(sessionId);
        Assert.That(finalSnap.CommitCursor, Is.EqualTo(250L));
        Assert.That(finalSnap.Completeness, Is.EqualTo(CompletenessStatus.Complete));
    }

    [Test]
    public void PreCancelledTokenInInspectAsyncThrowsOperationCanceledException()
    {
        using var workspace = new TempWorkspace("ovl-inspect-cancel");
        var store = new SqliteSessionStore(workspace.RootPath);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await store.InspectAsync("nonexistent-session", cts.Token)
        );
    }

    private static IEnumerable<TestCaseData> TerminalCorruptionCases()
    {
        yield return new TestCaseData(
            "deleted-first-record",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM records WHERE append_index = 1;"))
        );
        yield return new TestCaseData(
            "deleted-middle-record",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM records WHERE append_index = 2;"))
        );
        yield return new TestCaseData(
            "deleted-last-record",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM records WHERE append_index = (SELECT commit_cursor FROM session);"))
        );
        yield return new TestCaseData(
            "excess-records-past-cursor",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET commit_cursor = commit_cursor - 1;"))
        );
        yield return new TestCaseData(
            "negative-commit-cursor",
            (Action<SqliteConnection>)(conn => RebuildSessionWithoutChecksAndMutate(conn, "UPDATE session SET commit_cursor = -1;"))
        );
        yield return new TestCaseData(
            "non-positive-append-index",
            (Action<SqliteConnection>)(conn => RebuildRecordsWithoutChecksAndMutate(conn, "UPDATE records SET append_index = 0 WHERE append_index = 1;"))
        );
        yield return new TestCaseData(
            "invalid-record-kind",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE records SET kind = 99 WHERE append_index = 1;"))
        );
        yield return new TestCaseData(
            "unregistered-segment-ref",
            (Action<SqliteConnection>)(conn =>
            {
                ExecuteNonQuery(conn, "PRAGMA foreign_keys = OFF;");
                ExecuteNonQuery(conn, "UPDATE records SET segment_id = 999 WHERE append_index = 1;");
            })
        );
        yield return new TestCaseData(
            "record-before-segment-boundary",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE clock_segments SET started_at_append = 2 WHERE segment_id = 1;"))
        );
        yield return new TestCaseData(
            "segment-started-past-cursor",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "INSERT INTO clock_segments (segment_id, source_id, clock_kind, tick_frequency_hz, started_at_append) VALUES (99, 'ovl-sim', 'monotonic', 1000, 9999);"))
        );
        yield return new TestCaseData(
            "unsupported-schema-version",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE metadata SET value = '99' WHERE key = 'schema_version';"))
        );
        yield return new TestCaseData(
            "missing-canonical-version",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM metadata WHERE key = 'canonical_version';"))
        );
        yield return new TestCaseData(
            "unsupported-canonical-version",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE metadata SET value = 'OVL-CANON-99' WHERE key = 'canonical_version';"))
        );
        yield return new TestCaseData(
            "session-schema-mismatch",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET schema_version = '2.0';"))
        );
        yield return new TestCaseData(
            "missing-session-row",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM session;"))
        );
        yield return new TestCaseData(
            "complete-with-known-gap",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 1, quality_stage = 'source', known_count = 2 WHERE append_index = 2;"))
        );
        yield return new TestCaseData(
            "complete-with-unknown-gap",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 2, quality_stage = 'source', known_count = NULL WHERE append_index = 2;"))
        );
        yield return new TestCaseData(
            "complete-with-queue-overflow",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 5, quality_stage = 'ingress', known_count = 1 WHERE append_index = 2;"))
        );
        yield return new TestCaseData(
            "complete-with-cancelled-outcome",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET operational_outcome = 2;"))
        );
        yield return new TestCaseData(
            "complete-with-faulted-state",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET runtime_state = 5;"))
        );
        yield return new TestCaseData(
            "complete-with-recording-state",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET runtime_state = 2, operational_outcome = NULL;"))
        );
        yield return new TestCaseData(
            "complete-with-reasons",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness_reasons = '[\"KnownSourceLoss\"]';"))
        );
        yield return new TestCaseData(
            "malformed-reasons-json",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, operational_outcome = 2, completeness_reasons = '{not-json';"))
        );
        yield return new TestCaseData(
            "null-reasons-json-literal",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, operational_outcome = 2, completeness_reasons = 'null';"))
        );
        yield return new TestCaseData(
            "duplicate-reasons-json",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, operational_outcome = 2, completeness_reasons = '[\"UnknownTail\",\"UnknownTail\"]';"))
        );
        yield return new TestCaseData(
            "invalid-reason-identifier",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, operational_outcome = 2, completeness_reasons = '[\"bad reason!\"]';"))
        );
        yield return new TestCaseData(
            "undefined-runtime-state-enum",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET runtime_state = 99;"))
        );
        yield return new TestCaseData(
            "undefined-origin-enum",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET origin = 99;"))
        );
        yield return new TestCaseData(
            "finalized-null-outcome",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET operational_outcome = NULL, completeness = 2;"))
        );
        yield return new TestCaseData(
            "recording-with-outcome",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET runtime_state = 2, completeness = 2, operational_outcome = 1;"))
        );
        yield return new TestCaseData(
            "knowngap-null-count",
            (Action<SqliteConnection>)(conn =>
            {
                ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, completeness_reasons = '[\"KnownSourceLoss\"]';");
                ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 1, quality_stage = 'source', known_count = NULL WHERE append_index = 2;");
            })
        );
        yield return new TestCaseData(
            "unknowngap-with-count",
            (Action<SqliteConnection>)(conn =>
            {
                ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, completeness_reasons = '[\"UnknownSourceLoss\"]';");
                ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 2, quality_stage = 'source', known_count = 3 WHERE append_index = 2;");
            })
        );
        yield return new TestCaseData(
            "quality-invalid-seq-range",
            (Action<SqliteConnection>)(conn =>
            {
                ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, completeness_reasons = '[\"KnownSourceLoss\"]';");
                ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 1, quality_stage = 'source', known_count = 2, seq_start = 10, seq_end = 5 WHERE append_index = 2;");
            })
        );
        yield return new TestCaseData(
            "quality-null-stage",
            (Action<SqliteConnection>)(conn =>
            {
                ExecuteNonQuery(conn, "UPDATE session SET completeness = 2, completeness_reasons = '[\"UnknownSourceLoss\"]';");
                ExecuteNonQuery(conn, "UPDATE records SET kind = 3, signal_id = NULL, availability = NULL, validity = NULL, unit = NULL, mantissa = NULL, scale_exponent = NULL, format_id = NULL, raw_bytes = NULL, quality_kind = 2, quality_stage = NULL, known_count = NULL WHERE append_index = 2;");
            })
        );
    }

    private static IEnumerable<TestCaseData> AbandonedCorruptionCases()
    {
        yield return new TestCaseData(
            "abandoned-unsupported-canonical",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE metadata SET value = 'OVL-CANON-99' WHERE key = 'canonical_version';"))
        );
        yield return new TestCaseData(
            "abandoned-session-schema-mismatch",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET schema_version = '2.0';"))
        );
        yield return new TestCaseData(
            "abandoned-deleted-record",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "DELETE FROM records WHERE append_index = 2;"))
        );
        yield return new TestCaseData(
            "abandoned-malformed-reasons",
            (Action<SqliteConnection>)(conn => ExecuteNonQuery(conn, "UPDATE session SET completeness_reasons = 'not-json';"))
        );
    }

    private static async Task AssertTerminalCorruptionRejectedWithoutMutationAsync(
        string workspaceRoot,
        SqliteSessionStore store,
        string sessionId,
        string dbPath
    )
    {
        byte[] beforeHash = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        OracleIntegrityReport oracle = IndependentStorageIntegrityOracle.Verify(dbPath, sessionId);
        Assert.That(oracle.IsValid, Is.False, "Independent oracle must reject corrupted database.");

        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(sessionId));
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.OpenTerminalSnapshotAsync(sessionId));

        (int inspExit, _, string inspErr) = RunCli(
            "inspect",
            "--workspace",
            workspaceRoot,
            "--session",
            sessionId
        );
        Assert.That(inspExit, Is.EqualTo(6), inspErr);
        Assert.That(inspErr, Does.Not.Contain("Exception:"));

        (int strictExit, _, string strictErr) = RunCli(
            "inspect",
            "--workspace",
            workspaceRoot,
            "--session",
            sessionId,
            "--require-complete"
        );
        Assert.That(strictExit, Is.EqualTo(6), strictErr);
        Assert.That(strictErr, Does.Not.Contain("Exception:"));

        (int repExit, _, string repErr) = RunCli(
            "replay",
            "--workspace",
            workspaceRoot,
            "--session",
            sessionId,
            "--digest"
        );
        Assert.That(repExit, Is.EqualTo(6), repErr);

        byte[] afterHash = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        Assert.That(afterHash, Is.EqualTo(beforeHash), "Read-only inspection and replay must never mutate database bytes.");
        Assert.That(File.Exists(dbPath + "-wal"), Is.False, "Read-only operations must not create a WAL sidecar.");
    }

    private static void MutateSqlite(string dbPath, Action<SqliteConnection> mutate)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        using var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        mutate(conn);
        ExecuteNonQuery(conn, "PRAGMA wal_checkpoint(TRUNCATE);");
        ExecuteNonQuery(conn, "PRAGMA journal_mode = DELETE;");
    }

    private static void RebuildSessionWithoutChecksAndMutate(SqliteConnection conn, string sql)
    {
        ExecuteNonQuery(
            conn,
            """
            CREATE TABLE session_tmp (
                id TEXT PRIMARY KEY,
                schema_version TEXT NOT NULL,
                origin INTEGER NOT NULL,
                acquisition_method INTEGER NOT NULL,
                provenance_verification INTEGER NOT NULL,
                source_id TEXT NOT NULL,
                source_version TEXT NOT NULL,
                generator_id TEXT,
                generator_version TEXT,
                scenario_id TEXT,
                scenario_version TEXT,
                scenario_content_hash TEXT,
                seed_u64 TEXT,
                created_utc TEXT NOT NULL,
                runtime_state INTEGER NOT NULL,
                operational_outcome INTEGER,
                completeness INTEGER NOT NULL,
                completeness_reasons TEXT NOT NULL,
                commit_cursor INTEGER NOT NULL,
                settings_json TEXT NOT NULL
            );
            INSERT INTO session_tmp SELECT * FROM session;
            DROP TABLE session;
            ALTER TABLE session_tmp RENAME TO session;
            """
        );
        ExecuteNonQuery(conn, sql);
    }

    private static void RebuildRecordsWithoutChecksAndMutate(SqliteConnection conn, string sql)
    {
        ExecuteNonQuery(conn, "PRAGMA foreign_keys = OFF;");
        ExecuteNonQuery(
            conn,
            """
            CREATE TABLE records_tmp (
                append_index INTEGER PRIMARY KEY,
                kind INTEGER NOT NULL,
                segment_id INTEGER NOT NULL,
                ticks INTEGER NOT NULL,
                channel TEXT,
                source_seq INTEGER,
                signal_id TEXT,
                availability INTEGER,
                validity INTEGER,
                unit TEXT,
                mantissa INTEGER,
                scale_exponent INTEGER,
                format_id TEXT,
                raw_bytes BLOB,
                quality_kind INTEGER,
                quality_stage TEXT,
                known_count INTEGER,
                seq_start INTEGER,
                seq_end INTEGER
            );
            INSERT INTO records_tmp SELECT * FROM records;
            DROP TABLE records;
            ALTER TABLE records_tmp RENAME TO records;
            """
        );
        ExecuteNonQuery(conn, sql);
    }

    private static void ExecuteNonQuery(SqliteConnection conn, string sql)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(CliAssemblyPath);
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start CLI process.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(15_000);
        Assert.That(exited, Is.True, "CLI process did not exit within 15 seconds.");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static string ResolveCliAssemblyPath()
    {
        AssemblyMetadataAttribute? attr = typeof(InspectionIntegrityAndParityTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a =>
                string.Equals(a.Key, "OpenVehicleLab.CliAssemblyPath", StringComparison.Ordinal)
            );
        return Path.GetFullPath(
            attr?.Value ?? throw new InvalidOperationException("Missing CliAssemblyPath metadata.")
        );
    }
}
