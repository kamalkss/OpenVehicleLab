using System.Buffers;
using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Integrity;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
public sealed class PassiveCanCaptureWorkflowTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-sb08-wire-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_workspace);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_workspace))
        {
            Directory.Delete(_workspace, recursive: true);
        }
    }

    [Test]
    public async Task FragmentedStartAndStopRepliesAcrossOddByteBoundariesCompleteCleanly()
    {
        byte[] startReply = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 4, [0x11, 0x22, 0x33, 0x44]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x18DAF110, CanFrameOptions.ExtendedId, 2, [0xAA, 0xBB]), 3, 300));
        byte[] stopReply = BuildV11Stream(
            (new ClockHeartbeatMessage(2, 0, 0, 0, 0, 2), 4, 1000),
            (new DeviceStatusMessage(2, 0, 2, WireDeviceState.TerminalComplete), 5, 1100));

        var duplex = new OddChunkCommandDuplexStream(startReply, stopReply, chunkSizes: [1, 3, 7, 2, 5]);
        var store = new SqliteSessionStore(_workspace);
        var snapshots = new List<PassiveCanCaptureSnapshot>();
        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            store,
            "sb08-odd-chunks",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            onSnapshot: s => { lock (snapshots) { snapshots.Add(s); } });

        await duplex.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() =>
        {
            lock (snapshots)
            {
                return snapshots.Any(s => s.CommittedObservationCount >= 2);
            }
        });

        stopCts.Cancel();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(result.StopSent, Is.True);
        Assert.That(result.TerminalState, Is.EqualTo(PassiveCanCaptureState.Complete));
        Assert.That(result.Recording.FinalizationConfirmed, Is.True);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(2));
        Assert.That(duplex.WrittenFrames.Count, Is.EqualTo(2));
        Assert.That(duplex.WrittenFrames[0], Is.EqualTo(PassiveCanControlRequest.CreateStartPassiveCan(500_000, 1)));
        Assert.That(duplex.WrittenFrames[1], Is.EqualTo(PassiveCanControlRequest.CreateStopCapture()));

        // Also verify CLI thin wrapper produces matching result.
        var cliDuplex = new OddChunkCommandDuplexStream(startReply, stopReply, chunkSizes: [3, 1, 5]);
        using var cliStopCts = new CancellationTokenSource();
        using var cliAbortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Task<UsbCaptureWorkflowResult> cliTask = CanBenchAcquisitionWorkflow.RunAsync(
            cliDuplex,
            store,
            "sb08-cli-wrapper",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: cliDuplex.Dispose,
            captureStopToken: cliStopCts.Token,
            hardAbortToken: cliAbortCts.Token);

        await cliDuplex.StartReceived.WaitAsync(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => cliDuplex.StartReplyFlushed);
        cliStopCts.Cancel();
        UsbCaptureWorkflowResult cliResult = await cliTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(cliResult.TriggerSent, Is.True);
        Assert.That(cliResult.Recording.CommittedObservationCount, Is.EqualTo(2));
    }

    [Test]
    public async Task CancellationBeforeFirstReadCompletesSendsZeroCommandsAndClosesTransportOnce()
    {
        var duplex = new BlockingFirstReadDuplexStream();
        var store = new SqliteSessionStore(_workspace);
        // Cancel before the run starts. Cancelling after the first read begins races the workflow,
        // which may already have passed its cancellation check and sent Start.
        using var stopCts = new CancellationTokenSource();
        stopCts.Cancel();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int closeCount = 0;

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            store,
            "sb08-cancel-before-read",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: () => { Interlocked.Increment(ref closeCount); duplex.Dispose(); },
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            cleanupDeadline: TimeSpan.FromSeconds(2));

        Assert.That(async () => await runTask.WaitAsync(TimeSpan.FromSeconds(5)), Throws.InstanceOf<OperationCanceledException>());
        Assert.That(duplex.WrittenBytesCount, Is.Zero, "Start or Stop must never be sent when cancelled before first read completes.");
        Assert.That(closeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task SimulatedUnplugMidRecordAbortsBoundedlyKeepsCommittedPrefixAndMarksUnknownTailExplicit()
    {
        byte[] prefixBytes = BuildV11Stream(
            (new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical), 1, 100),
            (new CanFrameObservationMessage(1, 1, 0x100, CanFrameOptions.None, 2, [0x11, 0x22]), 2, 200),
            (new CanFrameObservationMessage(2, 1, 0x101, CanFrameOptions.None, 2, [0x33, 0x44]), 3, 300));

        var duplex = new UnplugAfterPrefixDuplexStream(prefixBytes);
        var store = new SqliteSessionStore(_workspace);
        var snapshots = new List<PassiveCanCaptureSnapshot>();
        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        int closeCount = 0;

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            store,
            "sb08-unplug-mid-record",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: () => { Interlocked.Increment(ref closeCount); duplex.Dispose(); },
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            cleanupDeadline: TimeSpan.FromSeconds(2),
            onSnapshot: s => { lock (snapshots) { snapshots.Add(s); } });

        await WaitUntilAsync(() =>
        {
            lock (snapshots)
            {
                return snapshots.Any(s => s.CommittedObservationCount >= 2);
            }
        });

        duplex.SimulateUnplug();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.That(result.TerminalState, Is.EqualTo(PassiveCanCaptureState.Incomplete));
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Incomplete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(2));
        Assert.That(result.Recording.HasUnknownLoss || result.Recording.CompletenessReasons.Contains("UnknownTail"), Is.True);

        AssembledEvidenceSession persisted = await store.ReadCommittedSessionAsync("sb08-unplug-mid-record");
        Assert.That(persisted.Records.Count(r => r.Kind == RecordKind.RawBytes), Is.EqualTo(2));
        Assert.That(closeCount, Is.LessThanOrEqualTo(1));
    }

    [Test]
    public void CoreAndReplayRemainFreeOfSerialAndAdapterTypes()
    {
        Assembly coreAssembly = typeof(RecordingCoordinator).Assembly;
        Assembly replayAssembly = typeof(DiagnosticSessionReplay).Assembly;

        foreach (Assembly asm in new[] { coreAssembly, replayAssembly }.Distinct())
        {
            AssemblyName[] refs = asm.GetReferencedAssemblies();
            Assert.That(refs.Select(r => r.Name), Does.Not.Contain("System.IO.Ports"));
            Assert.That(refs.Select(r => r.Name), Does.Not.Contain("OpenVehicleLab.Adapters.Wire"));
            Assert.That(asm.GetTypes().Select(t => t.FullName), Has.None.Contains("SerialPort"));
        }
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

    private sealed class OddChunkCommandDuplexStream : Stream
    {
        private readonly Pipe _pipe = new();
        private readonly byte[] _startReply;
        private readonly byte[] _stopReply;
        private readonly int[] _chunkSizes;
        private readonly TaskCompletionSource _startReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly List<byte[]> _writtenFrames = [];
        private int _chunkIndex;
        private bool _disposed;

        public OddChunkCommandDuplexStream(byte[] startReply, byte[] stopReply, int[] chunkSizes)
        {
            _startReply = startReply;
            _stopReply = stopReply;
            _chunkSizes = chunkSizes;
        }

        public Task StartReceived => _startReceived.Task;
        public bool StartReplyFlushed { get; private set; }
        public IReadOnlyList<byte[]> WrittenFrames { get { lock (_writtenFrames) { return [.. _writtenFrames]; } } }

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

            int nextChunk = _chunkSizes[_chunkIndex++ % _chunkSizes.Length];
            int toCopy = (int)Math.Min(Math.Min(buffer.Length, nextChunk), result.Buffer.Length);
            var slice = result.Buffer.Slice(0, toCopy);
            slice.CopyTo(buffer.Span);
            _pipe.Reader.AdvanceTo(slice.End);
            return toCopy;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            byte[] copy = buffer.ToArray();
            lock (_writtenFrames)
            {
                _writtenFrames.Add(copy);
            }

            if (copy.Length == 12 && copy[5] == 0x02)
            {
                _startReceived.TrySetResult();
                await _pipe.Writer.WriteAsync(_startReply, cancellationToken).ConfigureAwait(false);
                await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);
                StartReplyFlushed = true;
            }
            else if (copy.Length == 12 && copy[5] == 0x03)
            {
                await _pipe.Writer.WriteAsync(_stopReply, cancellationToken).ConfigureAwait(false);
                await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) =>
            WriteAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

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

    private sealed class BlockingFirstReadDuplexStream : Stream
    {
        private readonly TaskCompletionSource _firstReadEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _unblockRead = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private long _writtenBytesCount;

        public Task FirstReadEntered => _firstReadEntered.Task;
        public long WrittenBytesCount => Interlocked.Read(ref _writtenBytesCount);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _firstReadEntered.TrySetResult();
            using var reg = cancellationToken.Register(() => _unblockRead.TrySetCanceled(cancellationToken));
            await _unblockRead.Task.ConfigureAwait(false);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Interlocked.Add(ref _writtenBytesCount, buffer.Length);
            return ValueTask.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count) =>
            Interlocked.Add(ref _writtenBytesCount, count);

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _unblockRead.TrySetException(new ObjectDisposedException(nameof(BlockingFirstReadDuplexStream)));
            base.Dispose(disposing);
        }
    }

    private sealed class UnplugAfterPrefixDuplexStream(byte[] prefixBytes) : Stream
    {
        private readonly Pipe _pipe = new();
        private bool _unplugged;

        public void SimulateUnplug()
        {
            _unplugged = true;
            _pipe.Writer.Complete(new IOException("Simulated USB unplug"));
        }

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
                if (_unplugged)
                {
                    throw new IOException("Simulated USB unplug");
                }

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
                await _pipe.Writer.WriteAsync(prefixBytes, cancellationToken).ConfigureAwait(false);
                await _pipe.Writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        public override void Write(byte[] buffer, int offset, int count) { }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _pipe.Writer.Complete();
            _pipe.Reader.Complete();
            base.Dispose(disposing);
        }
    }
}
