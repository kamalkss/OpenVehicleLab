using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Can;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Can;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class PassiveCanMonitorControllerTests
{
    private string _workspaceA = null!;
    private string _workspaceB = null!;

    [SetUp]
    public void SetUp()
    {
        _workspaceA = Path.Combine(Path.GetTempPath(), "ovl-sb08-wpf-a-" + Guid.NewGuid().ToString("N"));
        _workspaceB = Path.Combine(Path.GetTempPath(), "ovl-sb08-wpf-b-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspaceA);
        Directory.CreateDirectory(_workspaceB);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_workspaceA))
        {
            Directory.Delete(_workspaceA, recursive: true);
        }

        if (Directory.Exists(_workspaceB))
        {
            Directory.Delete(_workspaceB, recursive: true);
        }
    }

    [Test]
    public async Task DuplicateStopRequestsSendAtMostOneStartAndOneStopAndReopenExactSession()
    {
        byte[] startReply = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 4, [0x11, 0x22, 0x33, 0x44]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x100, CanFrameOptions.None, 4, [0x55, 0x66, 0x77, 0x88]), 3, 300));
        byte[] stopReply = BuildV11Stream(
            (new ClockHeartbeatMessage(2, 0, 0, 0, 0, 2), 4, 1000),
            (new DeviceStatusMessage(2, 0, 2, WireDeviceState.TerminalComplete), 5, 1100));

        var duplex = new FakeDuplexStream(startReply, stopReply);
        int closeCount = 0;
        var observedStates = new List<PassiveCanCaptureState>();
        var observedGenerations = new List<long>();

        using var vm = new CanFrameViewModel();
        Assert.That(CanFrameViewModel.PhysicalModeLocked, Is.True);
        Assert.That(PassiveCanMonitorController.PhysicalModeLocked, Is.True);

        vm.CaptureController.SnapshotChanged += snap =>
        {
            lock (observedStates)
            {
                observedStates.Add(snap.State);
                observedGenerations.Add(snap.GenerationId);
            }
        };

        Task<bool> runTask = vm.StartSyntheticCaptureAndReopenAsync(
            _workspaceA,
            "sb08-wpf-session",
            () => (duplex, () => { Interlocked.Increment(ref closeCount); duplex.Dispose(); }),
            bitrateBps: 500_000,
            busId: 1);

        await duplex.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => vm.ConfirmedCommitCursor >= 2);

        // The by-ID view follows the frames as they arrive, with the clock of the board.
        CanIdRow live = vm.IdRows.Single();
        Assert.That((live.IdText, live.Count, live.RateText), Is.EqualTo(("0x100", 2L, "10000 Hz")));
        Assert.That(live.Bytes.Select(b => b.Change), Is.All.EqualTo(CanByteChange.Increased));

        // Duplicate stop requests: only the first should trigger Stop.
        Assert.That(vm.RequestStopCapture(), Is.True);
        Assert.That(vm.RequestStopCapture(), Is.False);
        Assert.That(vm.RequestStopCapture(), Is.False);

        bool reopened = await runTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(reopened, Is.True);
        Assert.That(vm.CaptureState, Is.EqualTo(PassiveCanCaptureState.Complete));
        Assert.That(vm.ConfirmedCommitCursor, Is.GreaterThanOrEqualTo(2));
        Assert.That(vm.LoadedSessionKey, Is.EqualTo((_workspaceA, "sb08-wpf-session")));
        Assert.That(vm.Page.Count, Is.EqualTo(2));
        Assert.That(vm.IdRows.Single().CountText, Is.EqualTo("2 of 2"), "the saved recording replaces the live rows");

        Assert.That(duplex.StartCount, Is.EqualTo(1));
        Assert.That(duplex.StopCount, Is.EqualTo(1));
        Assert.That(closeCount, Is.EqualTo(1));

        lock (observedStates)
        {
            Assert.That(observedStates, Does.Contain(PassiveCanCaptureState.Starting));
            Assert.That(observedStates, Does.Contain(PassiveCanCaptureState.Capturing));
            Assert.That(observedStates, Does.Contain(PassiveCanCaptureState.Quiescing));
            Assert.That(observedStates, Does.Contain(PassiveCanCaptureState.Complete));
            for (int i = 1; i < observedGenerations.Count; i++)
            {
                Assert.That(observedGenerations[i], Is.GreaterThanOrEqualTo(observedGenerations[i - 1]));
            }
        }
    }

    [Test]
    public async Task StalledSqliteWriterAndWorkspaceSwitchMidRunNeverMutatesReplacementSessionOrLeaksTransport()
    {
        byte[] startReply = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x200, CanFrameOptions.None, 2, [0xAA, 0xBB]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x201, CanFrameOptions.None, 2, [0xCC, 0xDD]), 3, 300));

        var duplexA = new FakeDuplexStream(startReply, stopReply: []);
        var stallingStore = new StallingSessionStore();
        int closeCountA = 0;

        await using var controller = new PassiveCanMonitorController(
            storeFactory: ws => string.Equals(ws, _workspaceA, StringComparison.OrdinalIgnoreCase)
                ? stallingStore
                : new SqliteSessionStore(ws),
            coalesceInterval: TimeSpan.Zero);

        var snapshots = new List<PassiveCanMonitorSnapshot>();
        controller.SnapshotChanged += s => { lock (snapshots) { snapshots.Add(s); } };

        Task<PassiveCanCaptureResult?> captureA = controller.StartSyntheticCaptureAsync(
            _workspaceA,
            "stalled-session-a",
            () => (duplexA, () => { Interlocked.Increment(ref closeCountA); duplexA.Dispose(); }),
            cleanupDeadline: TimeSpan.FromMilliseconds(250),
            hardShutdownDeadline: TimeSpan.FromMilliseconds(250));

        await duplexA.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await stallingStore.AppendEntered.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => controller.GetSnapshot().ProvisionalFrameCount >= 2);

        // Provisional frames arrived, while confirmed SQLite cursor remained 0 because SQLite writer stalled!
        PassiveCanMonitorSnapshot beforeSwitch = controller.GetSnapshot();
        Assert.That(beforeSwitch.ProvisionalFrameCount, Is.EqualTo(2));
        Assert.That(beforeSwitch.ConfirmedCommitCursor, Is.Zero);
        Assert.That(beforeSwitch.State, Is.Not.EqualTo(PassiveCanCaptureState.Complete));

        long genBeforeSwitch = controller.GenerationId;

        // Switch workspace mid-run with bounded hard shutdown deadline.
        await controller.SelectSessionAsync(_workspaceB, "replacement-b", shutdownDeadline: TimeSpan.FromMilliseconds(300));

        PassiveCanMonitorSnapshot afterSwitch = controller.GetSnapshot();
        Assert.That(afterSwitch.GenerationId, Is.GreaterThan(genBeforeSwitch));
        Assert.That(afterSwitch.WorkspaceRoot, Is.EqualTo(_workspaceB));
        Assert.That(afterSwitch.SessionId, Is.EqualTo("replacement-b"));
        Assert.That(afterSwitch.State, Is.EqualTo(PassiveCanCaptureState.Idle));
        Assert.That(afterSwitch.ProvisionalFrameCount, Is.Zero);
        Assert.That(afterSwitch.ConfirmedCommitCursor, Is.Zero);

        // Old transport must be closed within deadline (no leaked/pending transport).
        Assert.That(closeCountA, Is.EqualTo(1));
        Assert.That(duplexA.IsDisposed, Is.True);

        // Unblock stalled writer late and ensure old capture finishes without mutating replacement session or claiming Complete.
        stallingStore.Release();
        PassiveCanCaptureResult? resultA = await captureA.WaitAsync(TimeSpan.FromSeconds(5));
        if (resultA is not null)
        {
            Assert.That(resultA.TerminalState, Is.Not.EqualTo(PassiveCanCaptureState.Complete));
        }

        PassiveCanMonitorSnapshot finalSnapshot = controller.GetSnapshot();
        Assert.That(finalSnapshot.WorkspaceRoot, Is.EqualTo(_workspaceB));
        Assert.That(finalSnapshot.SessionId, Is.EqualTo("replacement-b"));
        Assert.That(finalSnapshot.State, Is.EqualTo(PassiveCanCaptureState.Idle));
        Assert.That(finalSnapshot.ProvisionalFrameCount, Is.Zero);
        Assert.That(finalSnapshot.ConfirmedCommitCursor, Is.Zero);
    }

    [TestCase(false, TestName = "LateQuarantineAfterSessionSwitchDoesNotFaultReplacementSession")]
    [TestCase(true, TestName = "LateQuarantineAfterAbortThenSessionSwitchDoesNotFaultReplacementSession")]
    public async Task LateQuarantineDoesNotFaultReplacementSession(bool abortFirst)
    {
        byte[] startReply = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x200, CanFrameOptions.None, 2, [0xAA, 0xBB]), 2, 200));

        var duplexA = new FakeDuplexStream(startReply, stopReply: []);
        var stallingStore = new StallingSessionStore();
        await using var controller = new PassiveCanMonitorController(storeFactory: _ => stallingStore);

        // The old run cannot end before Release: its cleanup limits are far beyond the shutdown deadline below.
        TimeSpan neverInThisTest = TimeSpan.FromMinutes(5);
        Task<PassiveCanCaptureResult?> captureA = controller.StartSyntheticCaptureAsync(
            _workspaceA,
            "stalled-session-a",
            () => (duplexA, duplexA.Dispose),
            cleanupDeadline: neverInThisTest,
            recordingOptions: RecordingOptions.Default with { CleanupDeadline = neverInThisTest });
        await stallingStore.AppendEntered.WaitAsync(TimeSpan.FromSeconds(5));

        TimeSpan shutdownDeadline = TimeSpan.FromMilliseconds(300);
        Task abort = abortFirst ? controller.AbortAsync(shutdownDeadline) : Task.CompletedTask;
        await controller.SelectSessionAsync(_workspaceB, "replacement-b", shutdownDeadline);
        await abort;

        PassiveCanMonitorSnapshot afterSwitch = controller.GetSnapshot();
        Assert.Multiple(() =>
        {
            // The old transport is still owned, and that must stay visible and keep blocking a new start.
            Assert.That(afterSwitch.IsTransportQuarantined, Is.True);
            Assert.That(controller.QuarantineReason, Is.Not.Null.And.Not.Empty);

            // How the old capture ended says nothing about the session selected now.
            Assert.That(afterSwitch.SessionId, Is.EqualTo("replacement-b"));
            Assert.That(afterSwitch.State, Is.EqualTo(PassiveCanCaptureState.Idle));
            Assert.That(afterSwitch.HasUnknownTail, Is.False);
            Assert.That(afterSwitch.FailureStage, Is.Null);
            Assert.That(afterSwitch.FailureDetail, Is.Null);
        });

        stallingStore.Release();
        await captureA.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(controller.GetSnapshot().State, Is.EqualTo(PassiveCanCaptureState.Idle));
    }

    [Test]
    [Category("Slow")]
    public async Task StaleScheduledFlushAfterWorkspaceSwitchDoesNotDropReplacementProvisionalFrames()
    {
        byte[] startReplyA = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x01, 0x02]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x101, CanFrameOptions.None, 2, [0x03, 0x04]), 3, 300));
        byte[] startReplyB = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x200, CanFrameOptions.None, 2, [0xAA, 0xBB]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x201, CanFrameOptions.None, 2, [0xCC, 0xDD]), 3, 300));
        byte[] stopReplyB = BuildV11Stream(
            (new ClockHeartbeatMessage(2, 0, 0, 0, 0, 2), 4, 1000),
            (new DeviceStatusMessage(2, 0, 2, WireDeviceState.TerminalComplete), 5, 1100));

        var scheduledFlushes = new List<Action>();
        await using var controller = new PassiveCanMonitorController(
            coalesceInterval: TimeSpan.FromSeconds(10),
            scheduleFlush: (action, _) =>
            {
                lock (scheduledFlushes)
                {
                    scheduledFlushes.Add(action);
                }
            });

        var duplexA = new FakeDuplexStream(startReplyA, stopReply: []);
        Task<PassiveCanCaptureResult?> runA = controller.StartSyntheticCaptureAsync(
            _workspaceA,
            "gen1-session",
            () => (duplexA, duplexA.Dispose),
            cleanupDeadline: TimeSpan.FromMilliseconds(250),
            hardShutdownDeadline: TimeSpan.FromMilliseconds(250));

        await duplexA.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => { lock (scheduledFlushes) { return scheduledFlushes.Count >= 1; } });

        Action staleFlushFromGen1;
        lock (scheduledFlushes)
        {
            staleFlushFromGen1 = scheduledFlushes[0];
        }

        // Switch workspace and start generation 2 while generation 1's coalesced flush is still pending.
        var duplexB = new FakeDuplexStream(startReplyB, stopReplyB);
        Task<PassiveCanCaptureResult?> runB = controller.StartSyntheticCaptureAsync(
            _workspaceB,
            "gen2-session",
            () => (duplexB, duplexB.Dispose));

        await duplexB.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => controller.GetSnapshot().ProvisionalFrameCount >= 2);
        await WaitUntilAsync(() => { lock (scheduledFlushes) { return scheduledFlushes.Count >= 2; } });

        // Fire the stale generation-1 flush callback BEFORE generation 2's flush runs.
        staleFlushFromGen1();

        // Now fire generation 2's flush callback; its buffered provisional frames must NOT have been cleared!
        Action gen2Flush;
        lock (scheduledFlushes)
        {
            gen2Flush = scheduledFlushes[^1];
        }

        gen2Flush();

        PassiveCanMonitorSnapshot snapB = controller.GetSnapshot();
        Assert.That(snapB.SessionId, Is.EqualTo("gen2-session"));
        Assert.That(snapB.ProvisionalRows.Length, Is.GreaterThanOrEqualTo(1), "Stale gen-1 flush must not clear gen-2 buffered provisional frames.");

        controller.RequestStop();
        PassiveCanCaptureResult? resultB = await runB.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(resultB, Is.Not.Null);
        Assert.That(resultB!.TerminalState, Is.EqualTo(PassiveCanCaptureState.Complete));
        await runA.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public void DesktopCoreAndReplayRemainFreeOfSerialPortTypes()
    {
        SerialFreeGuard.AssertAssembly(typeof(RecordingCoordinator).Assembly);
        SerialFreeGuard.AssertAssembly(typeof(DiagnosticSessionReplay).Assembly);
#if OVL_CAR
        SerialFreeGuard.AssertTypeSignatures(typeof(CanFrameViewModel));
#else
        SerialFreeGuard.AssertAssembly(typeof(CanFrameViewModel).Assembly);
#endif
    }

    private static async Task WaitUntilAsync(Func<bool> predicate, int timeoutMs = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail("Timed out waiting for condition.");
            }

            await Task.Delay(15);
        }
    }

    private static byte[] BuildV11Stream(params (WireMessage Msg, ulong Seq, ulong Ticks)[] items)
    {
        const ulong bootId = 0xAABBCCDDEEFF0011UL;
        using var ms = new MemoryStream();
        byte[] buf = new byte[WireConstants.MaxWireFrameBytes];
        foreach ((WireMessage msg, ulong seq, ulong ticks) in items)
        {
            WireParseStatus status = WireFrameCodec.EncodeMessage(
                msg,
                bootId,
                seq,
                ticks,
                buf,
                out int written,
                WireConstants.ProtocolMinorV11);
            Assert.That(status, Is.EqualTo(WireParseStatus.Ok));
            ms.Write(buf, 0, written);
        }

        return ms.ToArray();
    }

    private sealed class FakeDuplexStream(byte[] startReply, byte[] stopReply) : Stream
    {
        private readonly Pipe _pipe = new();
        private readonly TaskCompletionSource _startReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _startCount;
        private int _stopCount;
        private bool _disposed;

        public Task StartReceived => _startReceived.Task;
        public int StartCount => Volatile.Read(ref _startCount);
        public int StopCount => Volatile.Read(ref _stopCount);
        public bool IsDisposed => Volatile.Read(ref _disposed);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var result = await _pipe.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (result.Buffer.IsEmpty && result.IsCompleted)
            {
                return 0;
            }

            int toCopy = (int)Math.Min(buffer.Length, result.Buffer.Length);
            var slice = result.Buffer.Slice(0, toCopy);
            slice.CopyTo(buffer.Span);
            _pipe.Reader.AdvanceTo(slice.End);
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 12 && buffer.Span[5] == 0x02)
            {
                Interlocked.Increment(ref _startCount);
                _startReceived.TrySetResult();
                if (startReply.Length > 0)
                {
                    await _pipe.Writer.WriteAsync(startReply, cancellationToken).ConfigureAwait(false);
                    await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            else if (buffer.Length == 12 && buffer.Span[5] == 0x03)
            {
                Interlocked.Increment(ref _stopCount);
                if (stopReply.Length > 0)
                {
                    await _pipe.Writer.WriteAsync(stopReply, cancellationToken).ConfigureAwait(false);
                    await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public override void Write(byte[] buffer, int offset, int count) { }
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed)
            {
                _disposed = true;
                _pipe.Writer.Complete();
                _pipe.Reader.Complete();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class StallingSessionStore : ISessionStore
    {
        private readonly TaskCompletionSource _appendEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _releaseGate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task AppendEntered => _appendEntered.Task;
        public void Release() => _releaseGate.TrySetResult();

        public ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            ValueTask.FromResult<ISessionWriter>(new StallingWriter(request.SessionId, _appendEntered, _releaseGate));

        private sealed class StallingWriter(string sessionId, TaskCompletionSource appendEntered, TaskCompletionSource releaseGate) : ISessionWriter
        {
            public string SessionId => sessionId;
            public long CommittedCursor => 0;

            public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;

            public async ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken)
            {
                appendEntered.TrySetResult();
                await releaseGate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
                long last = batch.Records.Count == 0
                    ? batch.ExpectedPreviousCursor
                    : batch.Records[^1].AppendIndex;
                return new CommitReceipt(
                    batch.ExpectedPreviousCursor,
                    batch.Records.Count == 0 ? batch.ExpectedPreviousCursor : batch.Records[0].AppendIndex,
                    last,
                    batch.Records.Count);
            }

            public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken) =>
                ValueTask.CompletedTask;

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }
}
