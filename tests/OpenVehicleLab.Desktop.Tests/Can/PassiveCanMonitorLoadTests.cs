using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipelines;
using System.Windows.Threading;
using NUnit.Framework;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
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
[Category("Slow")]
public sealed class PassiveCanMonitorLoadTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-sb10-wpf-" + Guid.NewGuid().ToString("N"));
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
    public async Task Nominal12000FramesMonitorDispatchLagStopLatencyAndSqliteReconcile()
    {
        const int targetFrames = 12_000;
        const int uniqueIds = 600; // > MaxProvisionalKeys (512) to exercise overflow accounting
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 0,
            tickStepUs: 5_000,
            heartbeatEveryFrames: 200,
            uniqueCanIds: uniqueIds);

        await using var uiDispatcher = await StaDispatcherHost.StartAsync();
        var dispatchLagsMs = new List<double>();
        var lagGate = new object();
        var pendingUiWork = new List<Task>();
        long lastGen = 0;

        await using var controller = new PassiveCanMonitorController(
            storeFactory: _ => measuringStore,
            coalesceInterval: PassiveCanMonitorController.DefaultUiCoalesceInterval);

        controller.SnapshotChanged += snap =>
        {
            long emittedTs = Stopwatch.GetTimestamp();
            Task uiTask = uiDispatcher.Dispatcher.InvokeAsync(() =>
            {
                double lagMs = (Stopwatch.GetTimestamp() - emittedTs) * 1000.0 / Stopwatch.Frequency;
                lock (lagGate)
                {
                    dispatchLagsMs.Add(lagMs);
                    Assert.That(snap.GenerationId, Is.GreaterThanOrEqualTo(lastGen));
                    lastGen = snap.GenerationId;
                    Assert.That(snap.ProvisionalRows.Length, Is.LessThanOrEqualTo(PassiveCanMonitorController.MaxRecentProvisionalRows));
                }
            }).Task;

            lock (lagGate)
            {
                pendingUiWork.Add(uiTask);
            }
        };

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memBefore = GC.GetTotalMemory(true);
        using var proc = Process.GetCurrentProcess();
        TimeSpan cpuBefore = proc.TotalProcessorTime;
        var wallWatch = Stopwatch.StartNew();

        Task<PassiveCanCaptureResult?> runTask = controller.StartSyntheticCaptureAsync(
            _workspace,
            "sb10-wpf-nominal-12k",
            () => (duplex, duplex.Dispose),
            bitrateBps: 500_000,
            busId: 1);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromSeconds(20));
        if (completed == runTask)
        {
            PassiveCanCaptureResult? early = await runTask;
            Assert.Fail($"Monitor capture ended early: {early?.TerminalState} - {early?.Recording.FailureDetail}");
        }

        var stopWatch = Stopwatch.StartNew();
        Assert.That(controller.RequestStop(), Is.True);
        PassiveCanCaptureResult? result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        Task[] toAwait;
        lock (lagGate)
        {
            toAwait = [.. pendingUiWork];
        }
        await Task.WhenAll(toAwait).WaitAsync(TimeSpan.FromSeconds(5));

        wallWatch.Stop();
        TimeSpan cpuDelta = proc.TotalProcessorTime - cpuBefore;
        double cpuPct = wallWatch.Elapsed.TotalMilliseconds > 0
            ? (cpuDelta.TotalMilliseconds / (wallWatch.Elapsed.TotalMilliseconds * Environment.ProcessorCount)) * 100.0
            : 0.0;
        long memAfter = GC.GetTotalMemory(true);
        double memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.TerminalState, Is.EqualTo(PassiveCanCaptureState.Complete));
        Assert.That(result.Recording.FinalizationConfirmed, Is.True);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        PassiveCanMonitorSnapshot finalSnap = controller.GetSnapshot();
        Assert.That(finalSnap.ConfirmedObservationCount, Is.EqualTo(targetFrames));
        int expectedOverflowFrames = (targetFrames / uniqueIds) * (uniqueIds - PassiveCanMonitorController.MaxProvisionalKeys);
        Assert.That(finalSnap.ProvisionalOverflowKeyCount, Is.EqualTo(expectedOverflowFrames));

        LatencyStats uiStats;
        lock (lagGate)
        {
            uiStats = LatencyStats.Compute([.. dispatchLagsMs]);
        }

        Assert.That(uiStats.Count, Is.GreaterThan(0));
        Assert.That(uiStats.P95, Is.LessThan(150.0));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-wpf-nominal-12k");
        ledger.Reconcile(reopened, expectComplete: true, expectedFrameCount: targetFrames, expectedOutcome: OperationalOutcome.StoppedNormally);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        TestContext.Out.WriteLine(
            $"[SB10-WPF-Nominal-12k] frames={targetFrames} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"uiSnapshots={uiStats.Count} uiP50={uiStats.P50:F2}ms uiP95={uiStats.P95:F2}ms uiP99={uiStats.P99:F2}ms uiMax={uiStats.Max:F2}ms " +
            $"commitP95={commitStats.P95:F2}ms peakRing={duplex.PeakRingWatermark} cpuMs={cpuDelta.TotalMilliseconds:F1} " +
            $"cpuPct={cpuPct:F2}% memDelta={memDeltaMb:F2}MiB");
    }

    [Test]
    public async Task Burst4000FramesAt2000FpsMonitorPreservesZeroLossAndResponsiveStop()
    {
        const int targetFrames = 4_000;
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 2_000,
            tickStepUs: 500,
            heartbeatEveryFrames: 500,
            uniqueCanIds: 32);

        await using var uiDispatcher = await StaDispatcherHost.StartAsync();
        var dispatchLagsMs = new List<double>();
        var lagGate = new object();
        var pendingUiWork = new List<Task>();

        await using var controller = new PassiveCanMonitorController(
            storeFactory: _ => measuringStore,
            coalesceInterval: PassiveCanMonitorController.DefaultUiCoalesceInterval);

        controller.SnapshotChanged += snap =>
        {
            long emittedTs = Stopwatch.GetTimestamp();
            Task uiTask = uiDispatcher.Dispatcher.InvokeAsync(() =>
            {
                double lagMs = (Stopwatch.GetTimestamp() - emittedTs) * 1000.0 / Stopwatch.Frequency;
                lock (lagGate)
                {
                    dispatchLagsMs.Add(lagMs);
                    Assert.That(snap.ProvisionalRows.Length, Is.LessThanOrEqualTo(PassiveCanMonitorController.MaxRecentProvisionalRows));
                }
            }).Task;

            lock (lagGate)
            {
                pendingUiWork.Add(uiTask);
            }
        };

        long memBefore = GC.GetTotalMemory(true);
        using var proc = Process.GetCurrentProcess();
        TimeSpan cpuBefore = proc.TotalProcessorTime;
        var wallWatch = Stopwatch.StartNew();
        Task<PassiveCanCaptureResult?> runTask = controller.StartSyntheticCaptureAsync(
            _workspace,
            "sb10-wpf-burst-4k",
            () => (duplex, duplex.Dispose),
            bitrateBps: 500_000,
            busId: 1);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromSeconds(15));
        if (completed == runTask)
        {
            PassiveCanCaptureResult? early = await runTask;
            Assert.Fail($"Burst capture ended early: {early?.TerminalState} - {early?.Recording.FailureDetail}");
        }

        var stopWatch = Stopwatch.StartNew();
        Assert.That(controller.RequestStop(), Is.True);
        PassiveCanCaptureResult? result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        Task[] toAwait;
        lock (lagGate)
        {
            toAwait = [.. pendingUiWork];
        }
        await Task.WhenAll(toAwait).WaitAsync(TimeSpan.FromSeconds(5));

        wallWatch.Stop();
        TimeSpan cpuDelta = proc.TotalProcessorTime - cpuBefore;
        double cpuPct = wallWatch.Elapsed.TotalMilliseconds > 0
            ? (cpuDelta.TotalMilliseconds / (wallWatch.Elapsed.TotalMilliseconds * Environment.ProcessorCount)) * 100.0
            : 0.0;
        long memAfter = GC.GetTotalMemory(true);
        double memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.TerminalState, Is.EqualTo(PassiveCanCaptureState.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        LatencyStats uiStats;
        lock (lagGate)
        {
            uiStats = LatencyStats.Compute([.. dispatchLagsMs]);
        }

        Assert.That(uiStats.Count, Is.GreaterThan(0));
        Assert.That(uiStats.P95, Is.LessThan(150.0));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-wpf-burst-4k");
        ledger.Reconcile(reopened, expectComplete: true, expectedFrameCount: targetFrames, expectedOutcome: OperationalOutcome.StoppedNormally);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        TestContext.Out.WriteLine(
            $"[SB10-WPF-Burst-4k-2000fps] frames={targetFrames} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"uiSnapshots={uiStats.Count} uiP50={uiStats.P50:F2}ms uiP95={uiStats.P95:F2}ms uiP99={uiStats.P99:F2}ms uiMax={uiStats.Max:F2}ms " +
            $"commitP95={commitStats.P95:F2}ms peakRing={duplex.PeakRingWatermark} cpuMs={cpuDelta.TotalMilliseconds:F1} " +
            $"cpuPct={cpuPct:F2}% memDelta={memDeltaMb:F2}MiB");
    }

    [Test]
    public async Task SlowSqliteSinkAndForcedDisconnectInMonitorMarksLossOrUnknownTailAndStopsCleanly()
    {
        // Part A: Slow SQLite sink with overload accounting and bounded Stop
        var slowLedger = new CanSequenceLedger();
        var baseStoreA = new SqliteSessionStore(_workspace);
        var slowStore = new MeasuringSessionStore(baseStoreA, artificialDelay: TimeSpan.FromMilliseconds(15));

        using var duplexSlow = new DeterministicCanDuplexStream(
            slowLedger,
            targetFrames: null,
            framesPerSecond: 0,
            tickStepUs: 500,
            heartbeatEveryFrames: 100,
            uniqueCanIds: 16,
            deviceRingCapacity: 64,
            // A stop has to write out all that is buffered, 16 records for each slow commit, before the 2 s hard stop
            // below. On Windows the 15 ms delay lasts 15 to 50 ms, so only a small buffer can be drained in time.
            pipePauseThresholdBytes: 4 * 1024);

        var options = new RecordingOptions
        {
            QueueCapacity = 64,
            BatchRecordLimit = 16,
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
            CleanupDeadline = TimeSpan.FromSeconds(2),
        };

        await using var controller = new PassiveCanMonitorController(
            storeFactory: _ => slowStore,
            coalesceInterval: TimeSpan.FromMilliseconds(50));

        Task<PassiveCanCaptureResult?> slowTask = controller.StartSyntheticCaptureAsync(
            _workspace,
            "sb10-wpf-slow-sink",
            () => (duplexSlow, duplexSlow.Dispose),
            cleanupDeadline: TimeSpan.FromSeconds(2),
            hardShutdownDeadline: TimeSpan.FromSeconds(2),
            recordingOptions: options);

        await WaitUntilAsync(() => slowStore.CommittedRecords >= 64 && slowLedger.DroppedCount > 0, timeoutMs: 10_000);

        PassiveCanMonitorSnapshot midSnap = controller.GetSnapshot();
        Assert.That(midSnap.ProvisionalFrameCount, Is.GreaterThanOrEqualTo(midSnap.ConfirmedObservationCount));

        var stopWatch = Stopwatch.StartNew();
        Assert.That(controller.RequestStop(), Is.True);
        PassiveCanCaptureResult? slowResult = await slowTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        Assert.That(slowResult, Is.Not.Null, $"{controller.GetSnapshot().FailureStage}: {controller.GetSnapshot().FailureDetail}; stop took {stopWatch.Elapsed.TotalMilliseconds:F0} ms");
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        Assert.That(slowResult!.Recording.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(slowResult.Recording.KnownLostCount, Is.EqualTo(slowLedger.DroppedCount));

        AssembledEvidenceSession reopenedSlow = await baseStoreA.ReadCommittedSessionAsync("sb10-wpf-slow-sink");
        slowLedger.Reconcile(reopenedSlow, expectComplete: false, expectedFrameCount: (int)slowLedger.EmittedCount);

        TestContext.Out.WriteLine(
            $"[SB10-WPF-SlowSink] emitted={slowLedger.EmittedCount} dropped={slowLedger.DroppedCount} " +
            $"peakRing={duplexSlow.PeakRingWatermark} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"completeness={slowResult.Recording.Completeness}");

        // Part B: Forced disconnect mid-run on a fresh workspace session
        string workspaceB = Path.Combine(Path.GetTempPath(), "ovl-sb10-wpf-disc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspaceB);
        try
        {
            var discLedger = new CanSequenceLedger();
            var baseStoreB = new SqliteSessionStore(workspaceB);
            using var duplexDisc = new DeterministicCanDuplexStream(
                discLedger,
                targetFrames: null,
                framesPerSecond: 0,
                tickStepUs: 5_000,
                heartbeatEveryFrames: 100,
                uniqueCanIds: 16,
                forceDisconnectAfterFrames: 500);

            await using var discController = new PassiveCanMonitorController(
                storeFactory: _ => baseStoreB,
                coalesceInterval: TimeSpan.FromMilliseconds(50));

            var discWatch = Stopwatch.StartNew();
            PassiveCanCaptureResult? discResult = await discController.StartSyntheticCaptureAsync(
                workspaceB,
                "sb10-wpf-forced-disconnect",
                () => (duplexDisc, duplexDisc.Dispose),
                cleanupDeadline: TimeSpan.FromSeconds(2),
                hardShutdownDeadline: TimeSpan.FromSeconds(2),
                recordingOptions: options).WaitAsync(TimeSpan.FromSeconds(10));
            discWatch.Stop();

            Assert.That(discResult, Is.Not.Null);
            Assert.That(discWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
            Assert.That(discResult!.TerminalState, Is.Not.EqualTo(PassiveCanCaptureState.Complete));
            Assert.That(discResult.Recording.HasUnknownLoss, Is.True);

            PassiveCanMonitorSnapshot discSnap = discController.GetSnapshot();
            Assert.That(discSnap.HasUnknownTail, Is.True);

            AssembledEvidenceSession reopenedDisc = await baseStoreB.ReadCommittedSessionAsync("sb10-wpf-forced-disconnect");
            discLedger.Reconcile(reopenedDisc, expectComplete: false, expectedFrameCount: null, expectedOutcome: OperationalOutcome.Faulted);

            TestContext.Out.WriteLine(
                $"[SB10-WPF-ForcedDisconnect] committedObs={discResult.Recording.CommittedObservationCount} " +
                $"emitted={discLedger.EmittedCount} elapsedMs={discWatch.Elapsed.TotalMilliseconds:F2} " +
                $"state={discResult.TerminalState} completeness={discResult.Recording.Completeness}");
        }
        finally
        {
            if (Directory.Exists(workspaceB))
            {
                Directory.Delete(workspaceB, recursive: true);
            }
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

    private sealed class StaDispatcherHost : IAsyncDisposable
    {
        private readonly Thread _thread;
        public Dispatcher Dispatcher { get; }

        private StaDispatcherHost(Thread thread, Dispatcher dispatcher)
        {
            _thread = thread;
            Dispatcher = dispatcher;
        }

        public static Task<StaDispatcherHost> StartAsync()
        {
            var tcs = new TaskCompletionSource<StaDispatcherHost>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                tcs.SetResult(new StaDispatcherHost(Thread.CurrentThread, dispatcher));
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            return tcs.Task;
        }

        public ValueTask DisposeAsync()
        {
            Dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            _thread.Join(TimeSpan.FromSeconds(2));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class CanSequenceLedger
    {
        private readonly object _gate = new();
        private readonly Dictionary<uint, (uint CanId, byte Dlc, byte[] Payload, bool Admitted)> _frames = [];
        private long _emittedCount;
        private long _droppedCount;

        public long EmittedCount
        {
            get { lock (_gate) { return _emittedCount; } }
        }

        public long DroppedCount
        {
            get { lock (_gate) { return _droppedCount; } }
        }

        public void RecordFrame(uint frameSeq, uint canId, byte dlc, byte[] payload, bool admitted)
        {
            lock (_gate)
            {
                _frames[frameSeq] = (canId, dlc, payload, admitted);
                if (admitted)
                {
                    _emittedCount++;
                }
                else
                {
                    _droppedCount++;
                }
            }
        }

        public void Reconcile(
            AssembledEvidenceSession session,
            bool expectComplete,
            int? expectedFrameCount,
            OperationalOutcome? expectedOutcome = null)
        {
            Assert.That(session.Provenance.Origin, Is.EqualTo(EvidenceOrigin.Physical));
            Assert.That(session.ClockSegments.Length, Is.GreaterThanOrEqualTo(1));

            var observedSeqs = new List<uint>();
            long qualityKnownLost = 0;

            foreach (AssembledRecord record in session.Records)
            {
                if (record.Kind == RecordKind.QualityEvent && record.Quality is not null)
                {
                    qualityKnownLost += record.Quality.KnownCount ?? 0;
                    continue;
                }

                if (record.Kind != RecordKind.RawBytes)
                {
                    continue;
                }

                Assert.That(record.RawPayload, Is.Not.Null);
                CanRawEnvelopeV1 env = CanRawEnvelopeV1.Decode(record.RawPayload!);
                Assert.That(env.Data.Length, Is.EqualTo(8));

                uint frameSeq = BinaryPrimitives.ReadUInt32LittleEndian(env.Data.AsSpan()[..4]);
                uint complement = BinaryPrimitives.ReadUInt32LittleEndian(env.Data.AsSpan()[4..8]);
                Assert.That(complement, Is.EqualTo(~frameSeq));

                lock (_gate)
                {
                    Assert.That(_frames.TryGetValue(frameSeq, out var expected), Is.True);
                    Assert.That(expected.Admitted, Is.True);
                    Assert.That(env.CanId, Is.EqualTo(expected.CanId));
                    Assert.That(env.Dlc, Is.EqualTo(expected.Dlc));
                    Assert.That(env.Data.ToArray(), Is.EqualTo(expected.Payload));
                }

                observedSeqs.Add(frameSeq);
            }

            for (int i = 1; i < observedSeqs.Count; i++)
            {
                Assert.That(observedSeqs[i], Is.GreaterThan(observedSeqs[i - 1]));
            }

            if (expectedFrameCount.HasValue)
            {
                Assert.That(observedSeqs.Count, Is.EqualTo(expectedFrameCount.Value));
            }

            Assert.That(session.ObservationCount, Is.EqualTo(observedSeqs.Count));

            if (expectComplete)
            {
                Assert.That(session.Completeness, Is.EqualTo(CompletenessStatus.Complete));
                Assert.That(session.TerminalAppendIndex, Is.GreaterThanOrEqualTo(observedSeqs.Count));
                Assert.That(qualityKnownLost, Is.Zero);
                Assert.That(observedSeqs.Count, Is.EqualTo(EmittedCount));
                for (int i = 0; i < observedSeqs.Count; i++)
                {
                    Assert.That(observedSeqs[i], Is.EqualTo((uint)(i + 1)));
                }
            }
            else
            {
                Assert.That(session.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
                if (DroppedCount > 0 && expectedFrameCount.HasValue)
                {
                    Assert.That(qualityKnownLost, Is.EqualTo(DroppedCount));
                }
            }

            if (expectedOutcome.HasValue)
            {
                Assert.That(session.OperationalOutcome, Is.EqualTo(expectedOutcome.Value));
            }
        }
    }

    private sealed class DeterministicCanDuplexStream : Stream
    {
        private const ulong BootId = 0xAABBCCDDEEFF0011UL;
        private readonly CanSequenceLedger _ledger;
        private readonly int? _targetFrames;
        private readonly int _framesPerSecond;
        private readonly ulong _tickStepUs;
        private readonly int _heartbeatEveryFrames;
        private readonly int _uniqueCanIds;
        private readonly int _deviceRingCapacity;
        private readonly int? _forceDisconnectAfterFrames;
        private readonly Pipe _pipe;
        private readonly CancellationTokenSource _stopSignal = new();
        private readonly TaskCompletionSource _allTargetFramesEmitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly byte[] _encodeScratch = new byte[WireConstants.MaxWireFrameBytes];
        private Task? _producerTask;
        private int _startCount;
        private int _stopCount;
        private int _disposedFlag;
        private int _writerCompleted;
        private int _peakRingWatermark = 1;
        private volatile bool _disconnected;

        public DeterministicCanDuplexStream(
            CanSequenceLedger ledger,
            int? targetFrames,
            int framesPerSecond,
            ulong tickStepUs,
            int heartbeatEveryFrames,
            int uniqueCanIds = 16,
            int deviceRingCapacity = 0,
            long? pipePauseThresholdBytes = null,
            int? forceDisconnectAfterFrames = null)
        {
            _ledger = ledger;
            _targetFrames = targetFrames;
            _framesPerSecond = framesPerSecond;
            _tickStepUs = tickStepUs;
            _heartbeatEveryFrames = heartbeatEveryFrames;
            _uniqueCanIds = uniqueCanIds;
            _deviceRingCapacity = deviceRingCapacity;
            _forceDisconnectAfterFrames = forceDisconnectAfterFrames;
            _pipe = pipePauseThresholdBytes.HasValue
                ? new Pipe(new PipeOptions(
                    pauseWriterThreshold: pipePauseThresholdBytes.Value,
                    resumeWriterThreshold: pipePauseThresholdBytes.Value / 2))
                : new Pipe();
        }

        public Task AllTargetFramesEmitted => _allTargetFramesEmitted.Task;
        public int PeakRingWatermark => Volatile.Read(ref _peakRingWatermark);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadResult result = await _pipe.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (result.Buffer.IsEmpty && result.IsCompleted)
            {
                // Like a real port: bytes that already arrived are read first, then the unplug is reported.
                if (_disconnected)
                {
                    throw new IOException("Simulated USB disconnect");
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

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length == 12 && buffer.Span[5] == 0x02 && Interlocked.Increment(ref _startCount) == 1)
            {
                _producerTask = Task.Run(RunProducerAsync, CancellationToken.None);
            }
            else if (buffer.Length == 12 && buffer.Span[5] == 0x03 && Interlocked.Increment(ref _stopCount) == 1)
            {
                if (Volatile.Read(ref _disposedFlag) == 0)
                {
                    try { _stopSignal.Cancel(); } catch (ObjectDisposedException) { }
                }
            }

            return ValueTask.CompletedTask;
        }

        private async Task RunProducerAsync()
        {
            ulong wireSeq = 1;
            ulong deviceTickUs = 100;
            ulong emitted = 0;
            ulong dropped = 0;
            uint frameSeq = 0;
            uint highWatermark = 1;
            var ring = new Queue<(uint FrameSeq, uint CanId, byte[] Payload, ulong TickUs)>();

            try
            {
                WriteWireMessage(
                    new HelloMessage(1_000_000, 1, WireConstants.CapabilityPassiveCanListenOnly, WireConstants.OriginPhysical),
                    wireSeq++,
                    deviceTickUs);
                await _pipe.Writer.FlushAsync(_stopSignal.Token).ConfigureAwait(false);

                var rateClock = Stopwatch.StartNew();
                long generated = 0;

                while (!_stopSignal.IsCancellationRequested && (!_targetFrames.HasValue || generated < _targetFrames.Value))
                {
                    if (_framesPerSecond > 0)
                    {
                        double expectedSeconds = generated / (double)_framesPerSecond;
                        double remainingMs = (expectedSeconds - rateClock.Elapsed.TotalSeconds) * 1000.0;
                        if (remainingMs >= 2.0)
                        {
                            await Task.Delay((int)Math.Min(remainingMs - 1.0, 50.0), _stopSignal.Token).ConfigureAwait(false);
                        }
                    }

                    int batchTarget = _framesPerSecond > 0 ? 16 : 64;
                    for (int b = 0; b < batchTarget && !_stopSignal.IsCancellationRequested; b++)
                    {
                        if (_targetFrames.HasValue && generated >= _targetFrames.Value)
                        {
                            break;
                        }

                        frameSeq++;
                        generated++;
                        deviceTickUs += _tickStepUs;
                        uint canId = 0x100U + (uint)((frameSeq - 1) % (uint)_uniqueCanIds);
                        byte[] payload = new byte[8];
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), frameSeq);
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), ~frameSeq);

                        if (_deviceRingCapacity > 0 && ring.Count >= _deviceRingCapacity)
                        {
                            _ledger.RecordFrame(frameSeq, canId, 8, payload, admitted: false);
                            dropped++;
                        }
                        else
                        {
                            ring.Enqueue((frameSeq, canId, payload, deviceTickUs));
                            highWatermark = Math.Max(highWatermark, (uint)ring.Count);
                            UpdatePeakRingWatermark((int)highWatermark);
                        }
                    }

                    while (ring.Count > 0 && !_stopSignal.IsCancellationRequested)
                    {
                        var item = ring.Dequeue();
                        _ledger.RecordFrame(item.FrameSeq, item.CanId, 8, item.Payload, admitted: true);
                        emitted++;

                        WriteWireMessage(
                            new CanFrameObservationMessage(emitted, 1, item.CanId, CanFrameOptions.None, 8, [.. item.Payload]),
                            wireSeq++,
                            item.TickUs);

                        if (_heartbeatEveryFrames > 0 && emitted % (ulong)_heartbeatEveryFrames == 0)
                        {
                            WriteWireMessage(
                                new ClockHeartbeatMessage(emitted, dropped, 0, 0, 0, highWatermark),
                                wireSeq++,
                                item.TickUs + 10);
                        }

                        if (_forceDisconnectAfterFrames.HasValue && (int)emitted >= _forceDisconnectAfterFrames.Value)
                        {
                            await _pipe.Writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                            _disconnected = true;
                            CompleteWriterOnce();
                            return;
                        }
                    }

                    ValueTask<FlushResult> flushTask = _pipe.Writer.FlushAsync(_stopSignal.Token);
                    if (_deviceRingCapacity > 0 && !flushTask.IsCompleted)
                    {
                        while (!flushTask.IsCompleted && !_stopSignal.IsCancellationRequested)
                        {
                            await Task.Delay(2, _stopSignal.Token).ConfigureAwait(false);
                            for (int k = 0; k < 16 && !_stopSignal.IsCancellationRequested; k++)
                            {
                                frameSeq++;
                                generated++;
                                deviceTickUs += _tickStepUs;
                                uint canId = 0x100U + (uint)((frameSeq - 1) % (uint)_uniqueCanIds);
                                byte[] payload = new byte[8];
                                BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), frameSeq);
                                BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), ~frameSeq);

                                if (ring.Count >= _deviceRingCapacity)
                                {
                                    _ledger.RecordFrame(frameSeq, canId, 8, payload, admitted: false);
                                    dropped++;
                                }
                                else
                                {
                                    ring.Enqueue((frameSeq, canId, payload, deviceTickUs));
                                    highWatermark = Math.Max(highWatermark, (uint)ring.Count);
                                    UpdatePeakRingWatermark((int)highWatermark);
                                }
                            }
                        }
                    }

                    await flushTask.ConfigureAwait(false);
                }

                if (_targetFrames.HasValue && emitted >= (ulong)_targetFrames.Value)
                {
                    _allTargetFramesEmitted.TrySetResult();
                    try
                    {
                        await Task.Delay(Timeout.Infinite, _stopSignal.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }

            if (Volatile.Read(ref _disposedFlag) == 0 && Volatile.Read(ref _writerCompleted) == 0)
            {
                while (ring.Count > 0)
                {
                    var item = ring.Dequeue();
                    _ledger.RecordFrame(item.FrameSeq, item.CanId, 8, item.Payload, admitted: true);
                    emitted++;
                    WriteWireMessage(
                        new CanFrameObservationMessage(emitted, 1, item.CanId, CanFrameOptions.None, 8, [.. item.Payload]),
                        wireSeq++,
                        item.TickUs);
                }

                WriteWireMessage(
                    new ClockHeartbeatMessage(emitted, dropped, 0, 0, 0, highWatermark),
                    wireSeq++,
                    deviceTickUs + 50);
                WriteWireMessage(
                    new DeviceStatusMessage(emitted, dropped, highWatermark, WireDeviceState.TerminalComplete),
                    wireSeq++,
                    deviceTickUs + 100);
                await _pipe.Writer.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                CompleteWriterOnce();
            }
        }

        private void UpdatePeakRingWatermark(int value)
        {
            int current;
            while ((current = Volatile.Read(ref _peakRingWatermark)) < value)
            {
                if (Interlocked.CompareExchange(ref _peakRingWatermark, value, current) == current)
                {
                    break;
                }
            }
        }

        private void CompleteWriterOnce(Exception? error = null)
        {
            if (Interlocked.Exchange(ref _writerCompleted, 1) == 0)
            {
                _pipe.Writer.Complete(error);
            }
        }

        private void WriteWireMessage(WireMessage message, ulong seq, ulong ticks)
        {
            WireParseStatus status = WireFrameCodec.EncodeMessage(
                message,
                BootId,
                seq,
                ticks,
                _encodeScratch,
                out int written,
                WireConstants.ProtocolMinorV11);
            if (status != WireParseStatus.Ok)
            {
                throw new InvalidOperationException($"EncodeMessage failed: {status}");
            }

            Span<byte> dest = _pipe.Writer.GetSpan(written);
            _encodeScratch.AsSpan(0, written).CopyTo(dest);
            _pipe.Writer.Advance(written);
        }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposedFlag, 1) == 0)
            {
                try { _stopSignal.Cancel(); } catch (ObjectDisposedException) { }
                CompleteWriterOnce();
                _pipe.Reader.Complete();
                if (_producerTask is { } producer)
                {
                    try { producer.Wait(TimeSpan.FromSeconds(2)); } catch { }
                }

                _stopSignal.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class MeasuringSessionStore(ISessionStore inner, TimeSpan? artificialDelay = null) : ISessionStore
    {
        private readonly List<double> _commitLatenciesMs = [];
        private readonly object _gate = new();
        private long _committedRecords;

        public long CommittedRecords => Volatile.Read(ref _committedRecords);

        public double[] CommitLatenciesMs
        {
            get { lock (_gate) { return [.. _commitLatenciesMs]; } }
        }

        public async ValueTask<ISessionWriter> CreateSessionAsync(SessionInitRequest request, CancellationToken cancellationToken)
        {
            ISessionWriter writer = await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
            return new MeasuringWriter(writer, this, artificialDelay);
        }

        private void RecordCommit(double elapsedMs, int count)
        {
            Interlocked.Add(ref _committedRecords, count);
            lock (_gate)
            {
                _commitLatenciesMs.Add(elapsedMs);
            }
        }

        private sealed class MeasuringWriter(ISessionWriter inner, MeasuringSessionStore owner, TimeSpan? artificialDelay) : ISessionWriter
        {
            public string SessionId => inner.SessionId;
            public long CommittedCursor => inner.CommittedCursor;

            public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
                inner.MarkRecordingAsync(cancellationToken);

            public async ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken)
            {
                var sw = Stopwatch.StartNew();
                if (artificialDelay.HasValue && artificialDelay.Value > TimeSpan.Zero)
                {
                    await Task.Delay(artificialDelay.Value, cancellationToken).ConfigureAwait(false);
                }

                CommitReceipt receipt = await inner.AppendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
                sw.Stop();
                owner.RecordCommit(sw.Elapsed.TotalMilliseconds, receipt.CommittedRecordCount);
                return receipt;
            }

            public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken) =>
                inner.FinalizeAsync(finalization, cancellationToken);

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    private readonly record struct LatencyStats(int Count, double P50, double P95, double P99, double Max)
    {
        public static LatencyStats Compute(double[] samples)
        {
            if (samples.Length == 0)
            {
                return new LatencyStats(0, 0, 0, 0, 0);
            }

            double[] sorted = (double[])samples.Clone();
            Array.Sort(sorted);
            return new LatencyStats(
                sorted.Length,
                Percentile(sorted, 0.50),
                Percentile(sorted, 0.95),
                Percentile(sorted, 0.99),
                sorted[^1]);
        }

        private static double Percentile(double[] sorted, double p)
        {
            double idx = p * (sorted.Length - 1);
            int lo = (int)Math.Floor(idx);
            int hi = (int)Math.Ceiling(idx);
            if (lo == hi)
            {
                return sorted[lo];
            }

            return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
        }
    }
}
