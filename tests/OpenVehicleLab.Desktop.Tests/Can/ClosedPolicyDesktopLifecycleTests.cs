using System.Buffers;
using System.IO;
using System.IO.Pipelines;
using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Tests.Can;

[TestFixture]
[Apartment(ApartmentState.STA)]
public sealed class ClosedPolicyDesktopLifecycleTests
{
    private const string Build = "synthetic-sb15-desktop-build";
    private const string DeviceId = @"USB\VID_303A&PID_1001\SYNTH_DESKTOP_01";
    private static readonly DateTimeOffset Now = new(2030, 6, 1, 12, 0, 0, TimeSpan.Zero);

    private string _dir = null!;
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _dir = Path.Combine(Path.GetTempPath(), "ovl-sb15-desktop-" + Guid.NewGuid().ToString("N"));
        _workspace = Path.Combine(_dir, "ws");
        Directory.CreateDirectory(_workspace);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private string PolicyPath => Path.Combine(_dir, OpenPolicyLocation.FileName);

    private void WriteValidGrant(string scope = "G1CanListenOnly") =>
        File.WriteAllText(
            PolicyPath,
            "{\"schema\":\"" + OpenPolicy.SchemaId + "\",\"grants\":[{" +
            $"\"scope\":\"{scope}\",\"role\":\"UsbCaptureBridge\",\"deviceIdentity\":{System.Text.Json.JsonSerializer.Serialize(DeviceId)},\"buildId\":\"{Build}\",\"reviewedBy\":\"synthetic-reviewer\"," +
            $"\"issuedUtc\":\"{Now.AddHours(-1):yyyy-MM-ddTHH:mm:ss}Z\",\"expiresUtc\":\"{Now.AddHours(2):yyyy-MM-ddTHH:mm:ss}Z\"}}]}}");

    [Test]
    public async Task OrdinaryLockedBuildAndDeniedProfilesConstructZeroPhysicalObjects()
    {
        using var monitor = new CanFrameMonitor();
        Assert.That(PassiveCanMonitorController.PhysicalModeLocked, Is.True);
        Assert.That(CanFrameViewModel.PhysicalModeLocked, Is.True);
        Assert.That(monitor.ClosedPolicyHost.CompositionMode, Is.EqualTo(ClosedPolicyCompositionMode.LockedClosed));

        var descriptor = new ClosedPolicyEndpointDescriptor(DeviceRole.UsbCaptureBridge, DeviceId, "USB", "COM9", 1, "1000");
        ClosedPolicyStartResult lockedResult = await monitor.StartClosedPolicyCaptureAsync(
            OpenScope.G1CanListenOnly,
            descriptor,
            _workspace,
            "sb15-locked",
            TimeSpan.FromMinutes(1));
        Assert.That(lockedResult.Started, Is.False);
        Assert.That(lockedResult.PortOpened, Is.False);
        Assert.That(lockedResult.Decision.Reason, Is.EqualTo(OpenDenialReason.ScopeNotGranted));

        // Denied profile (G2Reserved) even with bench composition constructs 0 physical objects.
        WriteValidGrant("G2Reserved");
        var inventory = new StaticInventory([new PnpPortInventoryEntry("COM9", DeviceId, 1000)]);
        var factory = new CountingTransportFactory(() => new ScriptedDuplexStream([]));
        ClosedPolicyHostConfig benchConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, factory, new InProcessEndpointLeaseRegistry(), () => Now, Build, "desktop");
        monitor.ClosedPolicyHost = benchConfig;

        ClosedPolicyStartResult g2Denied = await monitor.StartClosedPolicyCaptureAsync(
            OpenScope.G2Reserved,
            descriptor,
            _workspace,
            "sb15-g2-denied",
            TimeSpan.FromMinutes(1));
        Assert.That(g2Denied.Started, Is.False);
        Assert.That(factory.CreateCount, Is.Zero);
        Assert.That(factory.OpenCount, Is.Zero);
    }

    [Test]
    public async Task StaleInputBeforeStartAndPartialReadsAndDeviceRemovalProduceHonestIncompleteStateAndReleaseLease()
    {
        WriteValidGrant();
        var inventory = new StaticInventory([new PnpPortInventoryEntry("COM9", DeviceId, 1000)]);
        var leases = new InProcessEndpointLeaseRegistry();

        // 1. Stale input: buffered bytes present before Start -> refused with 0 Start writes, Faulted, released lease.
        byte[] staleBytes = [0xAA, 0xBB, 0xCC, 0xDD];
        var staleStream = new ScriptedDuplexStream(staleBytes, chunkSize: 1, reportAsBufferedBeforeStart: true);
        var staleFactory = new CountingTransportFactory(() => staleStream);
        ClosedPolicyHostConfig staleConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, staleFactory, leases, () => Now, Build, "desktop");
        ClosedPolicyEndpointDescriptor endpoint = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1).Descriptor!;

        await using var controller = new PassiveCanMonitorController();
        ClosedPolicyStartResult staleRun = await controller.StartClosedPolicyCaptureAsync(
            staleConfig, OpenScope.G1CanListenOnly, endpoint, _workspace, "sb15-stale", TimeSpan.FromMinutes(1));

        Assert.That(staleRun.Started, Is.False);
        Assert.That(staleStream.StartWriteCount, Is.Zero, "Stale input before Start must prevent sending Start.");
        Assert.That(controller.GetSnapshot().State, Is.EqualTo(PassiveCanCaptureState.Faulted));
        Assert.That(controller.GetSnapshot().FailureStage, Is.EqualTo("StaleInput"));
        Assert.That(leases.IsLeased("COM9"), Is.False, "Lease must be released after stale-input refusal.");

        // 2. Partial reads (1-byte chunks) + Device removal mid-capture -> honest incomplete state, no second Start, released lease.
        byte[] prefix = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x123, CanFrameOptions.None, 2, [0x01, 0x02]), 2, 200));
        var partialStream = new ScriptedDuplexStream(prefix, chunkSize: 1, blockAfterPrefix: true);
        var partialFactory = new CountingTransportFactory(() => partialStream);
        ClosedPolicyHostConfig partialConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, partialFactory, leases, () => Now, Build, "desktop");

        var observedGenerations = new List<long>();
        controller.SnapshotChanged += snap =>
        {
            lock (observedGenerations)
            {
                observedGenerations.Add(snap.GenerationId);
            }
        };

        Task<ClosedPolicyStartResult> activeTask = controller.StartClosedPolicyCaptureAsync(
            partialConfig,
            OpenScope.G1CanListenOnly,
            endpoint,
            _workspace,
            "sb15-removal",
            TimeSpan.FromMinutes(1),
            cleanupDeadline: TimeSpan.FromMilliseconds(300),
            hardShutdownDeadline: TimeSpan.FromMilliseconds(300));

        await partialStream.StartWritten.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => controller.GetSnapshot().ConfirmedCommitCursor >= 1);

        long genDuringCapture = controller.GenerationId;
        await controller.NotifyDeviceRemovedAsync("COM9", TimeSpan.FromSeconds(2));

        ClosedPolicyStartResult removalResult = await activeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(removalResult.Started, Is.True);
        Assert.That(partialStream.StartWriteCount, Is.EqualTo(1), "Must send at most one Start.");
        Assert.That(partialStream.TotalWriteCount, Is.LessThanOrEqualTo(2), "Must send at most one Start and one Stop.");
        Assert.That(partialStream.DisposeCount, Is.EqualTo(1), "Transport must be closed once.");
        Assert.That(leases.IsLeased("COM9"), Is.False, "Lease must be released when close unblocks cleanly.");

        PassiveCanMonitorSnapshot snap = controller.GetSnapshot();
        Assert.That(snap.State, Is.EqualTo(PassiveCanCaptureState.Incomplete));
        Assert.That(snap.HasUnknownTail, Is.True);
        Assert.That(snap.FailureStage, Is.EqualTo("DeviceRemoved"));
        Assert.That(snap.GenerationId, Is.GreaterThan(genDuringCapture));

        // The recorder may outlive the 300 ms cleanup deadline and then keeps session.lock until it ends.
        await controller.WaitForSessionLockReleaseAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    [TestCase(false, TestName = "SessionLockIsReportedHeldWhileRecorderOutlivesCleanupDeadline")]
    [TestCase(true, TestName = "SessionLockIsReportedHeldAfterRecorderEndedBeforeItsWriter")]
    public async Task SessionLockIsReportedHeldUntilReleased(bool holdOnDispose)
    {
        const string session = "sb15-slow-recorder";
        WriteValidGrant();
        var inventory = new StaticInventory([new PnpPortInventoryEntry("COM9", DeviceId, 1000)]);
        ClosedPolicyEndpointDescriptor endpoint = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1).Descriptor!;
        var stream = new ScriptedDuplexStream([], blockAfterPrefix: true);
        ClosedPolicyHostConfig config = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, new CountingTransportFactory(() => stream), new InProcessEndpointLeaseRegistry(), () => Now, Build, "desktop");
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var controller = new PassiveCanMonitorController(
            workspace => new HeldLockStore(new SqliteSessionStore(workspace), release.Task, holdOnDispose));

        Task<ClosedPolicyStartResult> capture = controller.StartClosedPolicyCaptureAsync(
            config, OpenScope.G1CanListenOnly, endpoint, _workspace, session, TimeSpan.FromMinutes(1),
            cleanupDeadline: TimeSpan.FromMilliseconds(100));
        string lockPath = Path.Combine(_workspace, "sessions", session, "session.lock");
        try
        {
            await stream.StartWritten.WaitAsync(TimeSpan.FromSeconds(5));
            await controller.AbortAsync(TimeSpan.FromSeconds(2));
            await capture.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.That(controller.GetSnapshot().State, Is.EqualTo(PassiveCanCaptureState.Faulted));
            Assert.That(() => File.Open(lockPath, FileMode.Open).Dispose(), Throws.InstanceOf<IOException>());
            Assert.That(controller.IsSessionLockHeld, Is.True, "An ended capture must report that its recorder still holds the lock.");
            Assert.That(controller.GetSnapshot().RecorderNote, Is.Not.Empty);
            Assert.That(controller.WaitForSessionLockReleaseAsync().IsCompleted, Is.False);
        }
        finally
        {
            release.TrySetResult();
        }

        await controller.WaitForSessionLockReleaseAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.That(() => File.Open(lockPath, FileMode.Open).Dispose(), Throws.Nothing);
        await WaitUntilAsync(() => !controller.IsSessionLockHeld);
        Assert.That(controller.GetSnapshot().RecorderNote, Is.Empty);
    }

    [Test]
    public async Task WriteTimeoutAndBlockedReadOnCloseQuarantineOwnershipAndRefuseSecondStartUntilResolved()
    {
        WriteValidGrant();
        var inventory = new StaticInventory([new PnpPortInventoryEntry("COM9", DeviceId, 1000)]);
        var leases = new InProcessEndpointLeaseRegistry();
        ClosedPolicyEndpointDescriptor endpoint = ClosedPolicyEndpointSelector.Select(inventory, "COM9", 1).Descriptor!;

        // 1. Write timeout on Start -> Faulted, released lease.
        var writeTimeoutStream = new ScriptedDuplexStream([], blockAfterPrefix: true, failWriteWithTimeout: true);
        var timeoutFactory = new CountingTransportFactory(() => writeTimeoutStream);
        ClosedPolicyHostConfig timeoutConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, timeoutFactory, leases, () => Now, Build, "desktop");

        await using var controller = new PassiveCanMonitorController();
        ClosedPolicyStartResult timeoutRes = await controller.StartClosedPolicyCaptureAsync(
            timeoutConfig, OpenScope.G1CanListenOnly, endpoint, _workspace, "sb15-write-timeout", TimeSpan.FromMinutes(1));
        Assert.That(timeoutRes.Started, Is.True);
        Assert.That(controller.GetSnapshot().State, Is.EqualTo(PassiveCanCaptureState.Faulted));
        Assert.That(leases.IsLeased("COM9"), Is.False);

        // 2. Blocked read where close fails to unblock within deadline -> quarantined faulted ownership, refuses second Start.
        var unkillableReadStream = new UnblockResistantDuplexStream();
        var unkillableFactory = new CountingTransportFactory(() => unkillableReadStream);
        ClosedPolicyHostConfig unkillableConfig = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, unkillableFactory, leases, () => Now, Build, "desktop");

        Task<ClosedPolicyStartResult> blockedTask = controller.StartClosedPolicyCaptureAsync(
            unkillableConfig,
            OpenScope.G1CanListenOnly,
            endpoint,
            _workspace,
            "sb15-blocked-read",
            TimeSpan.FromMinutes(1),
            cleanupDeadline: TimeSpan.FromMilliseconds(100),
            hardShutdownDeadline: TimeSpan.FromMilliseconds(100));

        await unkillableReadStream.StartWritten.WaitAsync(TimeSpan.FromSeconds(5));

        // Trigger system suspend with a short deadline; close cannot unblock the read.
        await controller.NotifySystemSuspendAsync(TimeSpan.FromMilliseconds(120));

        Assert.That(controller.HasQuarantinedOwnership, Is.True);
        Assert.That(controller.GetSnapshot().IsTransportQuarantined, Is.True);
        Assert.That(leases.IsQuarantined("COM9"), Is.True);
        Assert.That(leases.IsQuarantined(DeviceId), Is.True);

        // Second Start must be refused with 0 new factory constructions while quarantined.
        int createsBefore = unkillableFactory.CreateCount;
        ClosedPolicyStartResult secondStart = await controller.StartClosedPolicyCaptureAsync(
            unkillableConfig, OpenScope.G1CanListenOnly, endpoint, _workspace, "sb15-second-start", TimeSpan.FromMinutes(1));
        Assert.That(secondStart.Started, Is.False);
        Assert.That(unkillableFactory.CreateCount, Is.EqualTo(createsBefore));

        // Resolving quarantine must be refused while the blocked read is still active.
        Assert.That(controller.TryResolveQuarantine(), Is.False, "Quarantine must not resolve while blocked read is still active.");

        // Resolving quarantine clears it so a new session can proceed, and releasing the blocked stream lets the old worker exit.
        unkillableReadStream.ReleaseBlockedRead();
        await blockedTask.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.That(controller.TryResolveQuarantine(), Is.True);
        Assert.That(controller.HasQuarantinedOwnership, Is.False);
        Assert.That(leases.IsQuarantined("COM9"), Is.False);

        // The blocked read made the recorder outlive the 100 ms cleanup deadline; it keeps session.lock until it ends.
        await controller.WaitForSessionLockReleaseAsync().WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task ConcurrentClosedPolicyStartsAllowExactlyOneAndRejectSecondWithZeroExtraOpens()
    {
        WriteValidGrant();
        var enteredOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseOpen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = new ScriptedDuplexStream([], blockAfterPrefix: true);
        var inventory = new BlockingFirstOpenInventory(
            [new PnpPortInventoryEntry("COM9", DeviceId, 1000)],
            enteredOpen,
            releaseOpen);
        var factory = new CountingTransportFactory(() => stream);
        var leases = new InProcessEndpointLeaseRegistry();
        ClosedPolicyHostConfig config = ClosedPolicyHostConfig.CreateBenchComposition(
            true, PolicyPath, inventory, factory, leases, () => Now, Build, "desktop");
        var endpoint = new ClosedPolicyEndpointDescriptor(DeviceRole.UsbCaptureBridge, DeviceId, "USB", "COM9", 1, "1000");

        await using var controller = new PassiveCanMonitorController();
        Task<ClosedPolicyStartResult> first = Task.Run(() => controller.StartClosedPolicyCaptureAsync(
            config, OpenScope.G1CanListenOnly, endpoint, _workspace, "sb15-conc-1", TimeSpan.FromMinutes(1)));

        await enteredOpen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Second concurrent start while first open is still in progress must fail immediately with 0 extra opens.
        ClosedPolicyStartResult second = await controller.StartClosedPolicyCaptureAsync(
            config, OpenScope.G1CanListenOnly, endpoint, _workspace, "sb15-conc-2", TimeSpan.FromMinutes(1));
        Assert.That(second.Started, Is.False);
        Assert.That(factory.CreateCount, Is.Zero);

        releaseOpen.TrySetResult();
        await stream.StartWritten.WaitAsync(TimeSpan.FromSeconds(5));
        await controller.AbortAsync(TimeSpan.FromSeconds(2));
        ClosedPolicyStartResult firstResult = await first.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(firstResult.Started, Is.True);
        Assert.That(factory.CreateCount, Is.EqualTo(1));
        Assert.That(factory.OpenCount, Is.EqualTo(1));
    }

    [Test]
    public void DesktopControllerAssemblyRemainsFreeOfSerialPortTypes()
    {
#if OVL_CAR
        SerialFreeGuard.AssertTypeSignatures(typeof(PassiveCanMonitorController));
#else
        SerialFreeGuard.AssertAssembly(typeof(PassiveCanMonitorController).Assembly);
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

    private sealed class HeldLockStore(ISessionStore inner, Task release, bool holdOnDispose) : ISessionStore
    {
        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken) =>
            new Writer(await inner.CreateSessionAsync(request, cancellationToken), release, holdOnDispose);

        private sealed class Writer(ISessionWriter inner, Task release, bool holdOnDispose) : ISessionWriter
        {
            public string SessionId => inner.SessionId;
            public long CommittedCursor => inner.CommittedCursor;
            public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) => inner.MarkRecordingAsync(cancellationToken);
            public ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken) =>
                inner.AppendBatchAsync(batch, cancellationToken);

            public async ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken)
            {
                if (!holdOnDispose)
                {
                    await release.ConfigureAwait(false);
                }

                await inner.FinalizeAsync(finalization, cancellationToken).ConfigureAwait(false);
            }

            // Like the SQLite writer whose thread did not stop in time.
            public ValueTask DisposeAsync() => holdOnDispose
                ? throw new SessionLockStillHeldException("Synthetic slow writer.", ReleaseAsync())
                : inner.DisposeAsync();

            private async Task ReleaseAsync()
            {
                await release.ConfigureAwait(false);
                await inner.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed class StaticInventory(IReadOnlyList<PnpPortInventoryEntry> entries) : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => entries;
    }

    private sealed class BlockingFirstOpenInventory(
        IReadOnlyList<PnpPortInventoryEntry> entries,
        TaskCompletionSource entered,
        TaskCompletionSource release) : IPnpPortInventoryProvider
    {
        private int _calls;

        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts()
        {
            if (Interlocked.Increment(ref _calls) == 1)
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }

            return entries;
        }
    }

    private sealed class CountingTransportFactory(Func<Stream> streamFactory) : IClosedPolicyTransportFactory
    {
        public int CreateCount { get; private set; }
        public int OpenCount { get; private set; }

        public IClosedPolicyTransport Create(ClosedPolicyEndpointDescriptor endpoint, int readBufferSize, int writeBufferSize)
        {
            CreateCount++;
            return new FakeTransport(streamFactory(), () => OpenCount++);
        }
    }

    private sealed class FakeTransport(Stream stream, Action onOpen) : IClosedPolicyTransport
    {
        public Stream BaseStream => stream;
        public int BytesToRead => stream is ScriptedDuplexStream s ? s.BufferedBytesCount : 0;
        public void Open() => onOpen();
        public void Dispose() => stream.Dispose();
    }

    private sealed class ScriptedDuplexStream : Stream
    {
        private readonly byte[] _initialBytes;
        private readonly int _chunkSize;
        private readonly bool _blockAfterPrefix;
        private readonly bool _failWriteWithTimeout;
        private readonly bool _reportAsBufferedBeforeStart;
        private readonly TaskCompletionSource _startWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _unblockRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _offset;
        private int _startWriteCount;
        private int _totalWriteCount;
        private int _disposeCount;

        public ScriptedDuplexStream(
            byte[] initialBytes,
            int chunkSize = int.MaxValue,
            bool blockAfterPrefix = false,
            bool failWriteWithTimeout = false,
            bool reportAsBufferedBeforeStart = false)
        {
            _initialBytes = initialBytes;
            _chunkSize = chunkSize;
            _blockAfterPrefix = blockAfterPrefix;
            _failWriteWithTimeout = failWriteWithTimeout;
            _reportAsBufferedBeforeStart = reportAsBufferedBeforeStart;
        }

        public int BufferedBytesCount => _reportAsBufferedBeforeStart ? _initialBytes.Length : 0;

        public Task StartWritten => _startWritten.Task;
        public int StartWriteCount => Volatile.Read(ref _startWriteCount);
        public int TotalWriteCount => Volatile.Read(ref _totalWriteCount);
        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_offset < _initialBytes.Length)
            {
                int count = Math.Min(Math.Min(_chunkSize, buffer.Length), _initialBytes.Length - _offset);
                _initialBytes.AsSpan(_offset, count).CopyTo(buffer.Span);
                _offset += count;
                return count;
            }

            if (_blockAfterPrefix)
            {
                await _unblockRead.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            return 0;
        }

        private static readonly byte[] StartCommandBytes = PassiveCanControlRequest.CreateStartPassiveCan(500_000, 1);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_failWriteWithTimeout)
            {
                throw new TimeoutException("Simulated USB write timeout.");
            }

            Interlocked.Increment(ref _totalWriteCount);
            if (buffer.Span.SequenceEqual(StartCommandBytes) &&
                Interlocked.Increment(ref _startWriteCount) == 1)
            {
                _startWritten.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        protected override void Dispose(bool disposing)
        {
            Interlocked.Increment(ref _disposeCount);
            _unblockRead.TrySetResult();
            base.Dispose(disposing);
        }
    }

    private sealed class UnblockResistantDuplexStream : Stream
    {
        private readonly TaskCompletionSource _startWritten = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _manualRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task StartWritten => _startWritten.Task;
        public void ReleaseBlockedRead() => _manualRelease.TrySetResult();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        // Ignores cancellationToken and Dispose to simulate a Windows driver read that close failed to unblock.
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await _manualRelease.Task.ConfigureAwait(false);
            return 0;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _startWritten.TrySetResult();
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => 0;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}
