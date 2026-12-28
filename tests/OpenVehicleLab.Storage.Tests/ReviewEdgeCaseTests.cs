using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class ReviewEdgeCaseTests
{
    private static Provenance CreateTestProvenance(string scenarioId = "edge-case") =>
        TestProvenanceFactory.CreateSynthetic(scenarioId);

    [Test]
    public async Task RepeatedIdenticalClockSegmentAnnouncementsDoNotLeakByteBudgetOrDeadlock()
    {
        using var workspace = new TempWorkspace("ovl-dup-seg");
        var store = new SqliteSessionStore(workspace.RootPath);
        // Tight byte budget (1024 bytes): 50 duplicate announcements * 128 bytes = 6400 bytes > 1024 bytes.
        // If duplicate announcements leaked reserved bytes, this would deadlock!
        var options = new RecordingOptions
        {
            QueueCapacity = 8,
            MaxIndividualPayloadBytes = 256,
            MaxQueuedAndInFlightBytes = 1024,
            BatchByteLimit = 1024,
            BatchRecordLimit = 4,
        };
        await using var source = new DuplicateClockSegmentSource(duplicateCount: 50);
        using var guardCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            options,
            "dup-seg-01",
            guardCts.Token
        );
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.ClockSegmentCount, Is.EqualTo(1));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(2));
    }

    [Test]
    public async Task NonContiguousAppendIndexInBatchRollsBackAtomically()
    {
        using var workspace = new TempWorkspace("ovl-noncontig");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest(
            "noncontig-01",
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
        var seg = new RegisteredClockSegment(
            new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000),
            0
        );
        var rec1 = new AssembledRecord(
            1,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 100),
            "sim/a",
            1,
            null,
            OwnedBytes.CopyFrom("raw-v1", [0x01]),
            null
        );
        var rec3 = new AssembledRecord(
            3,
            RecordKind.RawBytes,
            new ClockTimestamp(1, 200),
            "sim/a",
            3,
            null,
            OwnedBytes.CopyFrom("raw-v1", [0x02]),
            null
        );
        var badBatch = new EvidenceBatch(0, [seg], [rec1, rec3], 64);
        Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await writer.AppendBatchAsync(badBatch, CancellationToken.None)
        );
        SessionInspectionSnapshot snapshot = await store.InspectAsync("noncontig-01");
        Assert.That(snapshot.CommitCursor, Is.EqualTo(0L));
        Assert.That(snapshot.ObservationCount, Is.EqualTo(0));
    }

    [Test]
    public async Task PreCancelledTokenAbortsStartupCleanlyWithoutCreatingSession()
    {
        using var workspace = new TempWorkspace("ovl-precancel");
        var store = new SqliteSessionStore(workspace.RootPath);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(
            ScenarioCatalog.CleanWarmupId,
            42UL
        );
        Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                "precancel-01",
                cts.Token
            )
        );
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, "precancel-01");
        Assert.That(File.Exists(dbPath), Is.False);
    }

    [Test]
    public async Task DrainTimeoutExceedingCleanupDeadlineMarksIncompleteFinalization()
    {
        await using var source = new DuplicateClockSegmentSource(duplicateCount: 0);
        var hangingStore = new HangingWriterStore();
        var options = new RecordingOptions
        {
            CleanupDeadline = TimeSpan.FromMilliseconds(150),
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
        };
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            hangingStore,
            options,
            "drain-timeout-01"
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CompletenessReasons, Does.Contain("IncompleteFinalization"));
        Assert.That(result.CompletenessReasons, Does.Contain("UnknownTail"));
    }

    [Test]
    public async Task RecoverAsyncLeavesCleanlyFinalizedFaultedSessionUntouched()
    {
        using var workspace = new TempWorkspace("ovl-faulted-recover");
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
            "clean-fault-01"
        );
        Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        SessionRecoveryOutcome recovery = await store.RecoverAsync("clean-fault-01");
        Assert.That(recovery.Status, Is.EqualTo(SessionRecoveryStatus.AlreadyFinalized));
        SessionInspectionSnapshot snapshot = await store.InspectAsync("clean-fault-01");
        Assert.That(snapshot.RuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(snapshot.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(snapshot.CompletenessReasons, Does.Not.Contain("UncleanShutdown"));
    }

    [Test]
    public void RecordingOptionsRejectsByteBudgetTooSmallForMaxPayloadPlusMetadataOverhead()
    {
        var tooSmall = new RecordingOptions
        {
            MaxIndividualPayloadBytes = 512,
            MaxQueuedAndInFlightBytes = 512, // missing +128 metadata overhead
            BatchByteLimit = 1024,
        };
        Assert.Throws<ArgumentException>(() => tooSmall.Validate());
    }
}
