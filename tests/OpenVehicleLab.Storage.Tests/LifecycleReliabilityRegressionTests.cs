using System.Diagnostics;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class LifecycleReliabilityRegressionTests
{
    private static Provenance CreateProvenance(string scenarioId = "reliability-test") =>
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
            77UL
        );

    [Test]
    public async Task EnumeratorDisposalFailurePreventsCompleteAndPreservesPriorError()
    {
        using var workspace = new TempWorkspace("ovl-enum-dispose");
        var store = new SqliteSessionStore(workspace.RootPath);

        // Case A: normal enumeration completes, then enumerator DisposeAsync throws
        await using var cleanupFailSource = new FaultingEnumeratorSource(throwDuringMoveNext: false, throwOnDispose: true);
        RecordingResult resA = await RecordingCoordinator.RecordAsync(
            cleanupFailSource, store, RecordingOptions.Default, "enum-fail-a");

        Assert.That(resA.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
        Assert.That(resA.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(resA.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(resA.CompletenessReasons, Does.Contain("SourceCleanupFailure"));
        Assert.That(resA.FailureDetail, Does.Contain("Cleanup boom"));

        SessionInspectionSnapshot snapA = await store.InspectAsync("enum-fail-a");
        Assert.That(snapA.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snapA.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(snapA.CompletenessReasons, Does.Contain("SourceCleanupFailure"));

        // Case B: both MoveNextAsync and DisposeAsync throw -> original source error must be preserved
        await using var dualFailSource = new FaultingEnumeratorSource(throwDuringMoveNext: true, throwOnDispose: true);
        RecordingResult resB = await RecordingCoordinator.RecordAsync(
            dualFailSource, store, RecordingOptions.Default, "enum-fail-b");

        Assert.That(resB.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(resB.CompletenessReasons, Does.Contain("SourceFault"));
        Assert.That(resB.CompletenessReasons, Does.Contain("SourceCleanupFailure"));
        Assert.That(resB.FailureDetail, Does.Contain("Primary source error"));
    }

    [Test]
    public async Task DrainTimeoutDoesNotFinalizeWhileAppendIsActive()
    {
        using var releaseAppend = new ManualResetEventSlim(false);
        var trackingStore = new BlockedAppendTrackingStore(releaseAppend);

        await using var source = new FiniteCountSource(declaredExpectedCount: 1, actualEmitCount: 1);
        var options = new RecordingOptions
        {
            CleanupDeadline = TimeSpan.FromMilliseconds(100),
            MaxBatchAge = TimeSpan.FromMilliseconds(10)
        };

        try
        {
            RecordingResult result = await RecordingCoordinator.RecordAsync(
                source, trackingStore, options, "drain-no-finalize");

            Assert.That(result.FinalRuntimeState, Is.EqualTo(RuntimeSessionState.Faulted));
            Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
            Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
            Assert.That(result.CompletenessReasons, Does.Contain("IncompleteFinalization"));
            Assert.That(result.CompletenessReasons, Does.Contain("UnknownTail"));
            Assert.That(trackingStore.FinalizeCalled, Is.False,
                "Coordinator must not call FinalizeAsync while an active writer append has not terminated.");
        }
        finally
        {
            releaseAppend.Set();
        }
    }

    [Test]
    public async Task DelayedWorkerHoldsLockUntilExitThenReleasesForRecovery()
    {
        using var workspace = new TempWorkspace("ovl-delayed-lock");
        string sessionId = "delayed-exit-01";
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        string lockPath = WorkspacePaths.GetLockPath(workspace.RootPath, sessionId);
        Directory.CreateDirectory(WorkspacePaths.GetSessionDirectory(workspace.RootPath, sessionId));

        using var enteredHook = new ManualResetEventSlim(false);
        using var releaseWorker = new ManualResetEventSlim(false);

        Assert.That(SessionLock.TryAcquire(lockPath, out SessionLock? sessionLock), Is.True);
        var init = new SessionInitRequest(sessionId, "1.0", CreateProvenance(), DateTimeOffset.UtcNow, RecordingOptions.Default);

        var writer = new DedicatedSqliteSessionWriter(
            init,
            dbPath,
            sessionLock!,
            faultHook: (point, _) =>
            {
                if (point == WriterFaultPoint.BeforeCursorUpdate)
                {
                    enteredHook.Set();
                    releaseWorker.Wait(TimeSpan.FromSeconds(10));
                }
            },
            disposeJoinTimeout: TimeSpan.FromMilliseconds(250)
        );

        await writer.MarkRecordingAsync(CancellationToken.None);

        var seg = new RegisteredClockSegment(new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000), 0);
        var rec = new AssembledRecord(1, RecordKind.RawBytes, new ClockTimestamp(1, 100), "sim/a", 1, null, OwnedBytes.CopyFrom("raw-v1", [0x01]), null);
        Task<CommitReceipt> pendingAppend = writer.AppendBatchAsync(new EvidenceBatch(0, [seg], [rec], 64), CancellationToken.None).AsTask();

        Assert.That(enteredHook.Wait(TimeSpan.FromSeconds(5)), Is.True);

        // DisposeAsync MUST NOT falsely claim completion when worker is still blocked in BeforeCursorUpdate.
        SessionLockStillHeldException stillHeld = Assert.ThrowsAsync<SessionLockStillHeldException>(async () => await writer.DisposeAsync())!;
        Assert.That(stillHeld.Released.IsCompleted, Is.False);

        var store = new SqliteSessionStore(workspace.RootPath);

        // While worker is still active, recovery MUST see ActiveWriterDetected!
        SessionRecoveryOutcome whileActive = await store.RecoverAsync(sessionId);
        Assert.That(whileActive.Status, Is.EqualTo(SessionRecoveryStatus.ActiveWriterDetected));

        // Now unblock the worker; it finishes the transaction and exits RunWorkerLoop, releasing _sessionLock.
        releaseWorker.Set();
        await pendingAppend;
        await stillHeld.Released.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.That(SessionLock.TryAcquire(lockPath, out SessionLock? reacquired), Is.True, "Released must mean the lock is free.");
        reacquired!.Dispose();

        // Idempotent retry after worker exit completes cleanly and confirms release.
        await writer.DisposeAsync();
        await writer.DisposeAsync();

        SessionRecoveryOutcome afterExit = await store.RecoverAsync(sessionId);
        Assert.That(afterExit.Status, Is.EqualTo(SessionRecoveryStatus.RecoveredAsCrashed));
        Assert.That(afterExit.CommittedCursor, Is.EqualTo(1L));
    }

    [Test]
    public async Task BoundedWriterSubmissionQueueRejectsUnboundedConcurrentCalls()
    {
        using var workspace = new TempWorkspace("ovl-bounded-q");
        string sessionId = "bounded-q-01";
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        string lockPath = WorkspacePaths.GetLockPath(workspace.RootPath, sessionId);
        Directory.CreateDirectory(WorkspacePaths.GetSessionDirectory(workspace.RootPath, sessionId));

        using var enteredHook = new ManualResetEventSlim(false);
        using var releaseWorker = new ManualResetEventSlim(false);

        Assert.That(SessionLock.TryAcquire(lockPath, out SessionLock? sessionLock), Is.True);
        var init = new SessionInitRequest(sessionId, "1.0", CreateProvenance(), DateTimeOffset.UtcNow, RecordingOptions.Default);

        var writer = new DedicatedSqliteSessionWriter(
            init,
            dbPath,
            sessionLock!,
            faultHook: (point, _) =>
            {
                if (point == WriterFaultPoint.BeforeCursorUpdate)
                {
                    enteredHook.Set();
                    releaseWorker.Wait(TimeSpan.FromSeconds(10));
                }
            }
        );

        try
        {
            await writer.MarkRecordingAsync(CancellationToken.None);

            var seg = new RegisteredClockSegment(new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000), 0);
            var rec = new AssembledRecord(1, RecordKind.RawBytes, new ClockTimestamp(1, 100), "sim/a", 1, null, OwnedBytes.CopyFrom("raw-v1", [0x01]), null);
            Task<CommitReceipt> blockedTask = writer.AppendBatchAsync(new EvidenceBatch(0, [seg], [rec], 64), CancellationToken.None).AsTask();

            Assert.That(enteredHook.Wait(TimeSpan.FromSeconds(5)), Is.True);

            // Fill the bounded queue (MaxQueuedOperations = 8)
            var emptyBatch = new EvidenceBatch(1, [], [], 0);
            var queuedTasks = new List<Task<CommitReceipt>>(DedicatedSqliteSessionWriter.MaxQueuedOperations);
            for (int i = 0; i < DedicatedSqliteSessionWriter.MaxQueuedOperations; i++)
            {
                queuedTasks.Add(writer.AppendBatchAsync(emptyBatch, CancellationToken.None).AsTask());
            }

            // Next concurrent submission must fail fast with InvalidOperationException (never grow unbounded!)
            Assert.Throws<InvalidOperationException>(() =>
                _ = writer.AppendBatchAsync(emptyBatch, CancellationToken.None).AsTask());

            releaseWorker.Set();
            await blockedTask;
            await Task.WhenAll(queuedTasks);
        }
        finally
        {
            releaseWorker.Set();
            await writer.DisposeAsync();
        }
    }

    [Test]
    public async Task EarlyNormalSourceTerminationMarksIncompleteCaptureScope()
    {
        using var workspace = new TempWorkspace("ovl-early-end");
        var store = new SqliteSessionStore(workspace.RootPath);

        // Source declares 10 expected observations, but ends normally after only 3.
        await using var source = new FiniteCountSource(declaredExpectedCount: 10, actualEmitCount: 3);
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source, store, RecordingOptions.Default, "early-end-01");

        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.StoppedNormally));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(3));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CompletenessReasons, Does.Contain("IncompleteCaptureScope"));

        SessionInspectionSnapshot snap = await store.InspectAsync("early-end-01");
        Assert.That(snap.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(snap.CompletenessReasons, Does.Contain("IncompleteCaptureScope"));
    }

    [TestCase(3, 2)]
    [TestCase(3, 4)]
    [TestCase(3, 3)]
    public async Task ExactFiniteCountPolicyAgreesBetweenPreviewAndRecorder(int expected, int actual)
    {
        using var workspace = new TempWorkspace("ovl-exact-count");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var previewSource = new FiniteCountSource(expected, actual);
        await using var recordingSource = new FiniteCountSource(expected, actual);
        AssembledEvidenceSession preview = await InMemoryEvidenceAssembler.AssembleAsync(previewSource);
        RecordingResult recorded = await RecordingCoordinator.RecordAsync(recordingSource, store, sessionId: "exact-count");
        CompletenessStatus expectedStatus = expected == actual ? CompletenessStatus.Complete : CompletenessStatus.Incomplete;
        Assert.That(preview.Completeness, Is.EqualTo(expectedStatus));
        Assert.That(recorded.Completeness, Is.EqualTo(expectedStatus));
        Assert.That(recorded.CompletenessReasons, Is.EqualTo(preview.CompletenessReasons));
        Assert.That((await store.InspectAsync("exact-count")).Completeness, Is.EqualTo(expectedStatus));
    }

    [Test]
    public async Task SynchronousSourceStartupFailureFinalizesConservatively()
    {
        using var workspace = new TempWorkspace("ovl-startup-fail");
        var store = new SqliteSessionStore(workspace.RootPath);
        await using var source = new StartupFailureSource();
        RecordingResult result = await RecordingCoordinator.RecordAsync(source, store, sessionId: "startup-fail");
        Assert.That(result.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.CompletenessReasons, Does.Contain("SourceFault"));
        Assert.That(result.FailureDetail, Does.Contain("Startup failed"));
        SessionInspectionSnapshot snapshot = await store.InspectAsync("startup-fail");
        Assert.That(snapshot.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(snapshot.CommitCursor, Is.Zero);
    }

    private sealed class FaultingEnumeratorSource(bool throwDuringMoveNext, bool throwOnDispose) : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new(CreateProvenance("faulting-enum"));

        public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default) =>
            new FaultingEnumerable(throwDuringMoveNext, throwOnDispose);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private sealed class FaultingEnumerable(bool throwMove, bool throwDispose) : IAsyncEnumerable<SourceEvent>
        {
            public IAsyncEnumerator<SourceEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
                new FaultingEnumerator(throwMove, throwDispose);
        }

        private sealed class FaultingEnumerator(bool throwMove, bool throwDispose) : IAsyncEnumerator<SourceEvent>
        {
            private int _step;

            public SourceEvent Current { get; private set; } = null!;

            public ValueTask<bool> MoveNextAsync()
            {
                _step++;
                if (_step == 1)
                {
                    Current = new ClockSegmentAnnouncement(new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000));
                    return ValueTask.FromResult(true);
                }

                if (_step == 2)
                {
                    if (throwMove)
                    {
                        throw new IOException("Primary source error");
                    }

                    Current = new RawObservationEvent(new ClockTimestamp(1, 100), OwnedBytes.CopyFrom("raw-v1", [0x01]), "sim/a", 1);
                    return ValueTask.FromResult(true);
                }

                return ValueTask.FromResult(false);
            }

            public ValueTask DisposeAsync()
            {
                if (throwDispose)
                {
                    throw new IOException("Cleanup boom");
                }

                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class FiniteCountSource(long declaredExpectedCount, int actualEmitCount) : IObservationSource
    {
        public SourceDescriptor Descriptor { get; } = new(
            CreateProvenance("finite-scope"),
            expectedObservationCount: declaredExpectedCount);

        public async IAsyncEnumerable<SourceEvent> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var seg = new ClockSegment(1, "ovl-sim", "synthetic-monotonic", 1_000);
            yield return new ClockSegmentAnnouncement(seg);
            for (int i = 1; i <= actualEmitCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new RawObservationEvent(
                    new ClockTimestamp(1, i * 100),
                    OwnedBytes.CopyFrom("raw-v1", [0x01, 0x02]),
                    "sim/a",
                    i);
            }

            await Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class BlockedAppendTrackingStore(ManualResetEventSlim releaseAppend) : ISessionStore
    {
        public bool FinalizeCalled { get; private set; }

        public ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ISessionWriter>(new BlockedWriter(request.SessionId, releaseAppend, () => FinalizeCalled = true));

        private sealed class BlockedWriter(string sessionId, ManualResetEventSlim release, Action onFinalize) : ISessionWriter
        {
            public string SessionId { get; } = sessionId;
            public long CommittedCursor => 0;
            public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

            public async ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken)
            {
                await Task.Run(() => release.Wait(TimeSpan.FromSeconds(5)), CancellationToken.None).ConfigureAwait(false);
                return new CommitReceipt(0, 1, 1, 1);
            }

            public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cleanupToken)
            {
                onFinalize();
                return ValueTask.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
