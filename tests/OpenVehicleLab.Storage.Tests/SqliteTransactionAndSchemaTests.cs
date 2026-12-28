using Microsoft.Data.Sqlite;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class SqliteTransactionAndSchemaTests
{
    private static readonly byte[] SamplePayload = [0x01, 0x02, 0x03, 0x04];

    private static Provenance CreateTestProvenance(
        string scenarioId = "clean-warmup",
        ulong seed = 42UL
    ) =>
        new(
            EvidenceOrigin.Synthetic,
            AcquisitionMethod.Generator,
            ProvenanceVerification.SyntheticDeclared,
            "ovl-sim",
            "1.0.0",
            "ovl-sim",
            "1.0.0",
            scenarioId,
            "1.0",
            null,
            seed
        );

    [Test]
    public async Task CreateSessionEnforcesStrictSchemaWalFullSynchronousAndForeignKeys()
    {
        using var workspace = new TempWorkspace("ovl-pragma");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "pragma-check-01",
            "1.0",
            CreateTestProvenance(),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using (
            ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None)
        )
        {
            Assert.That(writer.CommittedCursor, Is.EqualTo(0L));
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "pragma-check-01");
        Assert.That(File.Exists(dbPath), Is.True);
        SessionInspectionSnapshot snapshot = await store.InspectAsync("pragma-check-01");
        Assert.That(snapshot.EffectiveJournalMode, Is.EqualTo("wal").IgnoreCase);
        Assert.That(snapshot.RuntimeState, Is.EqualTo(RuntimeSessionState.Created));
        Assert.That(snapshot.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snapshot.CommitCursor, Is.EqualTo(0L));
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
        };
        using var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT name, sql FROM sqlite_master WHERE type = 'table' AND name IN ('metadata', 'session', 'clock_segments', 'records');";
        using SqliteDataReader reader = cmd.ExecuteReader();
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            tables[reader.GetString(0)] = reader.GetString(1);
        }

        Assert.That(
            tables.Keys,
            Is.EquivalentTo(["metadata", "session", "clock_segments", "records"])
        );
        foreach ((string name, string sql) in tables)
        {
            Assert.That(sql, Does.Contain("STRICT").IgnoreCase, $"Table {name} must be STRICT.");
        }
    }

    [Test]
    [TestCase(0UL)]
    [TestCase(42UL)]
    [TestCase((ulong)long.MaxValue)]
    [TestCase((ulong)long.MaxValue + 1UL)]
    [TestCase(ulong.MaxValue)]
    public async Task Unsigned64BitSeedRoundTripsLosslessly(ulong seed)
    {
        using var workspace = new TempWorkspace("ovl-seed");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            seed
        );
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            $"seed-{seed}"
        );
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        SessionInspectionSnapshot snapshot = await store.InspectAsync(result.SessionId);
        Assert.That(snapshot.Provenance.Seed, Is.EqualTo(seed));
        AssembledEvidenceSession committed = await store.ReadCommittedSessionAsync(
            result.SessionId
        );
        Assert.That(committed.Provenance.Seed, Is.EqualTo(seed));
        // Verify canonical digest matches in-memory assembly bit-for-bit.
        await using DeterministicScenarioSource memorySource = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            seed
        );
        AssembledEvidenceSession inMemory = await InMemoryEvidenceAssembler.AssembleAsync(
            memorySource
        );
        string committedDigest = CanonicalEvidenceEncoder.EncodeAndHash(committed);
        string inMemoryDigest = CanonicalEvidenceEncoder.EncodeAndHash(inMemory);
        Assert.That(committedDigest, Is.EqualTo(inMemoryDigest));
    }

    [Test]
    public async Task ExpectedCursorMismatchRollsBackWithoutPartialWrites()
    {
        using var workspace = new TempWorkspace("ovl-cursor-mismatch");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "cursor-mismatch-01",
            "1.0",
            CreateTestProvenance(),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using ISessionWriter writer = await store.CreateSessionAsync(
            init,
            CancellationToken.None
        );
        await writer.MarkRecordingAsync(CancellationToken.None);
        var segment = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            StartedAtAppend: 0
        );
        AssembledRecord rec1 = CreateSampleObservationRecord(1, 1, 100);
        var badBatch = new EvidenceBatch(
            ExpectedPreviousCursor: 5,
            NewClockSegments: [segment],
            Records: [rec1],
            EstimatedPayloadBytes: 64
        );
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.AppendBatchAsync(badBatch, CancellationToken.None)
        );
        Assert.That(writer.CommittedCursor, Is.EqualTo(0L));
        SessionInspectionSnapshot snapshot = await store.InspectAsync("cursor-mismatch-01");
        Assert.That(snapshot.CommitCursor, Is.EqualTo(0L));
        Assert.That(snapshot.ClockSegmentCount, Is.EqualTo(0));
        Assert.That(snapshot.ObservationCount, Is.EqualTo(0));
    }

    [Test]
    public async Task FaultBeforeCursorUpdateAndBeforeCommitRollsBackAtomically()
    {
        using var workspace = new TempWorkspace("ovl-fault-rollback");
        var store = new SqliteSessionStore(workspace.RootPath);
        foreach (
            WriterFaultPoint faultPoint in new[]
            {
                WriterFaultPoint.BeforeCursorUpdate,
                WriterFaultPoint.AfterCursorUpdateBeforeCommit,
            }
        )
        {
            string sessionId = $"fault-{faultPoint}";
            var init = new SessionInitRequest(
                sessionId,
                "1.0",
                CreateTestProvenance(),
                DateTimeOffset.UtcNow,
                RecordingOptions.Default
            );
            bool armed = false;
            var hookedStore = new SqliteSessionStore(
                workspace.RootPath,
                (point, _) =>
                {
                    if (armed && point == faultPoint)
                    {
                        throw new IOException($"Injected fault at {point}.");
                    }
                }
            );
            await using ISessionWriter writer = await hookedStore.CreateSessionAsync(
                init,
                CancellationToken.None
            );
            await writer.MarkRecordingAsync(CancellationToken.None);
            var seg = new RegisteredClockSegment(
                new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
                StartedAtAppend: 0
            );
            var batch1 = new EvidenceBatch(
                0,
                [seg],
                [CreateSampleObservationRecord(1, 1, 100)],
                64
            );
            CommitReceipt receipt1 = await writer.AppendBatchAsync(batch1, CancellationToken.None);
            Assert.That(receipt1.LastCommittedAppendIndex, Is.EqualTo(1L));
            armed = true;
            var batch2 = new EvidenceBatch(
                1,
                [],
                [
                    CreateSampleObservationRecord(2, 1, 200),
                    CreateSampleObservationRecord(3, 1, 300),
                ],
                128
            );
            Assert.ThrowsAsync<IOException>(async () =>
                await writer.AppendBatchAsync(batch2, CancellationToken.None)
            );
            Assert.That(writer.CommittedCursor, Is.EqualTo(1L));
            SessionInspectionSnapshot snapshot = await store.InspectAsync(sessionId);
            Assert.That(snapshot.CommitCursor, Is.EqualTo(1L));
            Assert.That(snapshot.ObservationCount, Is.EqualTo(1));
        }
    }

    [Test]
    public async Task FaultAfterCommitBeforeAckPreservesCommittedBatchOnDisk()
    {
        using var workspace = new TempWorkspace("ovl-fault-after-commit");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "fault-after-commit",
            "1.0",
            CreateTestProvenance(),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        var hookedStore = new SqliteSessionStore(
            workspace.RootPath,
            (point, _) =>
            {
                if (point == WriterFaultPoint.AfterCommitBeforeAck)
                {
                    throw new IOException("Injected post-commit ack failure.");
                }
            }
        );
        await using (
            ISessionWriter writer = await hookedStore.CreateSessionAsync(
                init,
                CancellationToken.None
            )
        )
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
            var seg = new RegisteredClockSegment(
                new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
                StartedAtAppend: 0
            );
            var batch = new EvidenceBatch(0, [seg], [CreateSampleObservationRecord(1, 1, 100)], 64);
            Assert.ThrowsAsync<IOException>(async () =>
                await writer.AppendBatchAsync(batch, CancellationToken.None)
            );
        }

        SessionInspectionSnapshot snapshot = await store.InspectAsync("fault-after-commit");
        Assert.That(snapshot.CommitCursor, Is.EqualTo(1L));
        Assert.That(snapshot.ObservationCount, Is.EqualTo(1));
        Assert.That(snapshot.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
    }

    [Test]
    public async Task UnregisteredClockSegmentViolatesForeignKeyAndRollsBack()
    {
        using var workspace = new TempWorkspace("ovl-fk");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "fk-test-01",
            "1.0",
            CreateTestProvenance(),
            DateTimeOffset.UtcNow,
            RecordingOptions.Default
        );
        await using ISessionWriter writer = await store.CreateSessionAsync(
            init,
            CancellationToken.None
        );
        await writer.MarkRecordingAsync(CancellationToken.None);
        var badBatch = new EvidenceBatch(0, [], [CreateSampleObservationRecord(1, 99, 100)], 64);
        Assert.ThrowsAsync<SqliteException>(async () =>
            await writer.AppendBatchAsync(badBatch, CancellationToken.None)
        );
        SessionInspectionSnapshot snapshot = await store.InspectAsync("fk-test-01");
        Assert.That(snapshot.CommitCursor, Is.EqualTo(0L));
        Assert.That(snapshot.ObservationCount, Is.EqualTo(0));
    }

    [Test]
    public async Task LogicalStorageQuotaExhaustionFailsCleanlyWithoutPartialCommit()
    {
        using var workspace = new TempWorkspace("ovl-quota");
        var store = new SqliteSessionStore(workspace.RootPath);
        var options = new RecordingOptions { LogicalStorageQuotaBytes = 1024 };
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42UL
        );
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            options,
            "quota-test-01"
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.FailureDetail, Does.Contain("quota").IgnoreCase);
    }

    [Test]
    public async Task UnsupportedSchemaVersionIsRejectedWithoutMutation()
    {
        using var workspace = new TempWorkspace("ovl-schema-version");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using (
            DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
                ScenarioCatalog.CleanWarmupId,
                42UL
            )
        )
        {
            await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                "schema-v99"
            );
        }

        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "schema-v99");
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false,
        };
        using (var conn = new SqliteConnection(csb.ToString()))
        {
            conn.Open();
            using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE metadata SET value = '99' WHERE key = 'schema_version';";
            cmd.ExecuteNonQuery();
        }

        byte[] beforeBytes = await File.ReadAllBytesAsync(dbPath);
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await store.InspectAsync("schema-v99")
        );
        SessionRecoveryOutcome recovery = await store.RecoverAsync("schema-v99");
        Assert.That(recovery.Status, Is.EqualTo(SessionRecoveryStatus.CorruptOrUnsupported));
        byte[] afterBytes = await File.ReadAllBytesAsync(dbPath);
        Assert.That(
            afterBytes,
            Is.EqualTo(beforeBytes),
            "Unsupported schema database must not be mutated."
        );
    }

    [Test]
    public async Task CorruptDatabaseFileIsRejectedSafely()
    {
        using var workspace = new TempWorkspace("ovl-corrupt");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionDir = WorkspacePaths.GetSessionDirectory(workspace.RootPath, "corrupt-01");
        Directory.CreateDirectory(sessionDir);
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "corrupt-01");
        await File.WriteAllBytesAsync(dbPath, "NOT A SQLITE DATABASE AT ALL"u8.ToArray());
        Assert.ThrowsAsync<InvalidDataException>(async () =>
            await store.InspectAsync("corrupt-01")
        );
        SessionRecoveryOutcome recovery = await store.RecoverAsync("corrupt-01");
        Assert.That(recovery.Status, Is.EqualTo(SessionRecoveryStatus.CorruptOrUnsupported));
    }

    [Test]
    public void SessionIdRejectsPathTraversalAndIllegalCharacters()
    {
        Assert.Throws<ArgumentException>(() => WorkspacePaths.ValidateSessionId("../escape"));
        Assert.Throws<ArgumentException>(() => WorkspacePaths.ValidateSessionId("a/b"));
        Assert.Throws<ArgumentException>(() => WorkspacePaths.ValidateSessionId("a\\b"));
        Assert.Throws<ArgumentException>(() => WorkspacePaths.ValidateSessionId(""));
        Assert.Throws<ArgumentException>(() =>
            WorkspacePaths.ValidateSessionId(new string('a', 65))
        );
        Assert.Throws<ArgumentException>(() => WorkspacePaths.ValidateSessionId("has space"));
    }

    private static AssembledRecord CreateSampleObservationRecord(
        long appendIndex,
        int segmentId,
        long ticks
    )
    {
        return new AssembledRecord(
            appendIndex,
            RecordKind.RawBytes,
            new ClockTimestamp(segmentId, ticks),
            "sim/engine/rpm",
            appendIndex,
            Sample: null,
            RawPayload: OwnedBytes.CopyFrom("raw-v1", SamplePayload),
            Quality: null
        );
    }
}
