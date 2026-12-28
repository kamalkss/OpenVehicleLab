using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Pipelines;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Protocol.Framing;
using OpenVehicleLab.Protocol.Messages;
using OpenVehicleLab.Protocol.Parsing;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Adapters.Wire.Tests;

[TestFixture]
[NonParallelizable] // asserts on real time
public sealed class PassiveCanLoadAndSoakTests
{
    private string _workspace = null!;

    [SetUp]
    public void SetUp()
    {
        _workspace = Path.Combine(Path.GetTempPath(), "ovl-sb10-wire-" + Guid.NewGuid().ToString("N"));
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
    [Category("Slow")]
    public async Task Nominal12000FramesZeroLossReconcilesEveryRowOnSqliteReopen()
    {
        const int targetFrames = 12_000;
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 0, // deterministic max-rate for fast default suite
            tickStepUs: 5_000,  // 200 fps in device ticks (60 s simulated)
            heartbeatEveryFrames: 200);

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long memBefore = GC.GetTotalMemory(true);
        using var proc = Process.GetCurrentProcess();
        TimeSpan cpuBefore = proc.TotalProcessorTime;
        var wallWatch = Stopwatch.StartNew();

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-nominal-12k",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromSeconds(20));
        if (completed == runTask)
        {
            PassiveCanCaptureResult early = await runTask;
            Assert.Fail($"Capture ended before all {targetFrames} frames were emitted: {early.Recording.OperationalOutcome} - {early.Recording.FailureDetail}");
        }

        var stopWatch = Stopwatch.StartNew();
        stopCts.Cancel();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        wallWatch.Stop();
        TimeSpan cpuDelta = proc.TotalProcessorTime - cpuBefore;
        double cpuPct = wallWatch.Elapsed.TotalMilliseconds > 0
            ? (cpuDelta.TotalMilliseconds / (wallWatch.Elapsed.TotalMilliseconds * Environment.ProcessorCount)) * 100.0
            : 0.0;
        long memAfter = GC.GetTotalMemory(true);
        double memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

        Assert.That(result.TriggerSent, Is.True);
        Assert.That(result.StopSent, Is.True);
        Assert.That(result.Recording.FinalizationConfirmed, Is.True);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-nominal-12k");
        ledger.Reconcile(reopened, expectComplete: true, expectedFrameCount: targetFrames, expectedOutcome: OperationalOutcome.StoppedNormally);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        double ramGiB = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024.0 * 1024.0 * 1024.0);
        TestContext.Out.WriteLine(
            $"[SB10-Host] os=\"{Environment.OSVersion}\" cpus={Environment.ProcessorCount} ramGiB={ramGiB:F1}");
        TestContext.Out.WriteLine(
            $"[SB10-Nominal-12k] frames={targetFrames} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"commitCount={commitStats.Count} commitP50={commitStats.P50:F2}ms commitP95={commitStats.P95:F2}ms " +
            $"commitP99={commitStats.P99:F2}ms commitMax={commitStats.Max:F2}ms peakRing={duplex.PeakRingWatermark} " +
            $"cpuMs={cpuDelta.TotalMilliseconds:F1} cpuPct={cpuPct:F2}% memDelta={memDeltaMb:F2}MiB");
    }

    [Test]
    [Category("Slow")]
    public async Task Burst4000FramesAt2000FpsZeroLossReconcilesEveryRowOnSqliteReopen()
    {
        const int targetFrames = 4_000;
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 2_000, // real-time 2 s @ 2,000 fps burst
            tickStepUs: 500,        // 2,000 fps in device ticks (2 s simulated)
            heartbeatEveryFrames: 500);

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        long memBefore = GC.GetTotalMemory(true);
        using var proc = Process.GetCurrentProcess();
        TimeSpan cpuBefore = proc.TotalProcessorTime;
        var wallWatch = Stopwatch.StartNew();

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-burst-4k",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromSeconds(15));
        if (completed == runTask)
        {
            PassiveCanCaptureResult early = await runTask;
            Assert.Fail($"Capture ended before all {targetFrames} frames were emitted: {early.Recording.OperationalOutcome} - {early.Recording.FailureDetail}");
        }

        var stopWatch = Stopwatch.StartNew();
        stopCts.Cancel();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        wallWatch.Stop();
        TimeSpan cpuDelta = proc.TotalProcessorTime - cpuBefore;
        double cpuPct = wallWatch.Elapsed.TotalMilliseconds > 0
            ? (cpuDelta.TotalMilliseconds / (wallWatch.Elapsed.TotalMilliseconds * Environment.ProcessorCount)) * 100.0
            : 0.0;
        long memAfter = GC.GetTotalMemory(true);
        double memDeltaMb = (memAfter - memBefore) / (1024.0 * 1024.0);

        Assert.That(result.Recording.FinalizationConfirmed, Is.True);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-burst-4k");
        ledger.Reconcile(reopened, expectComplete: true, expectedFrameCount: targetFrames, expectedOutcome: OperationalOutcome.StoppedNormally);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        TestContext.Out.WriteLine(
            $"[SB10-Burst-4k-2000fps] frames={targetFrames} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"commitCount={commitStats.Count} commitP50={commitStats.P50:F2}ms commitP95={commitStats.P95:F2}ms " +
            $"commitP99={commitStats.P99:F2}ms commitMax={commitStats.Max:F2}ms peakRing={duplex.PeakRingWatermark} " +
            $"cpuMs={cpuDelta.TotalMilliseconds:F1} cpuPct={cpuPct:F2}% memDelta={memDeltaMb:F2}MiB");
    }

    [Test]
    [Category("Slow")]
    public async Task SlowSqliteSinkBoundedStopAndOverloadAccountingReconcilesPrefix()
    {
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var slowStore = new MeasuringSessionStore(baseStore, artificialDelay: TimeSpan.FromMilliseconds(15));

        // Bounded pipe + small device ring (64 frames) so slow SQLite backpressure causes deterministic device-ring drops.
        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: null,
            framesPerSecond: 0,
            tickStepUs: 500,
            heartbeatEveryFrames: 100,
            deviceRingCapacity: 64,
            pipePauseThresholdBytes: 16 * 1024);

        var options = new RecordingOptions
        {
            QueueCapacity = 64,
            BatchRecordLimit = 16,
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
            CleanupDeadline = TimeSpan.FromSeconds(2),
        };

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            slowStore,
            "sb10-slow-sink",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            cleanupDeadline: TimeSpan.FromSeconds(2),
            recordingOptions: options);

        // Wait until both SQLite commits and device-ring overload drops have occurred.
        await WaitUntilAsync(() => slowStore.CommittedRecords >= 64 && ledger.DroppedCount > 0, timeoutMs: 10_000);

        var stopWatch = Stopwatch.StartNew();
        stopCts.Cancel();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        Assert.That(result.Recording.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.KnownLostCount, Is.EqualTo(ledger.DroppedCount));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(ledger.EmittedCount));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-slow-sink");
        ledger.Reconcile(reopened, expectComplete: false, expectedFrameCount: (int)ledger.EmittedCount);

        TestContext.Out.WriteLine(
            $"[SB10-SlowSink] emitted={ledger.EmittedCount} dropped={ledger.DroppedCount} " +
            $"peakRing={duplex.PeakRingWatermark} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"completeness={result.Recording.Completeness}");
    }

    [Test]
    public async Task ForcedDisconnectMidCapturePreservesCommittedPrefixAndMarksUnknownTail()
    {
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: null,
            framesPerSecond: 0,
            tickStepUs: 5_000,
            heartbeatEveryFrames: 100,
            forceDisconnectAfterFrames: 600);

        var options = new RecordingOptions
        {
            BatchRecordLimit = 64,
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
            CleanupDeadline = TimeSpan.FromSeconds(2),
        };

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var totalWatch = Stopwatch.StartNew();
        PassiveCanCaptureResult result = await PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-forced-disconnect",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            cleanupDeadline: TimeSpan.FromSeconds(2),
            recordingOptions: options).WaitAsync(TimeSpan.FromSeconds(10));
        totalWatch.Stop();

        Assert.That(totalWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));
        Assert.That(result.Recording.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.OperationalOutcome, Is.EqualTo(OperationalOutcome.Faulted));
        Assert.That(result.Recording.HasUnknownLoss, Is.True);
        Assert.That(result.Recording.CommittedObservationCount, Is.GreaterThan(0));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-forced-disconnect");
        ledger.Reconcile(reopened, expectComplete: false, expectedFrameCount: null);

        TestContext.Out.WriteLine(
            $"[SB10-ForcedDisconnect] committedObs={result.Recording.CommittedObservationCount} " +
            $"emitted={ledger.EmittedCount} elapsedMs={totalWatch.Elapsed.TotalMilliseconds:F2} " +
            $"outcome={result.Recording.OperationalOutcome} completeness={result.Recording.Completeness}");
    }

    [Test]
    public async Task BoundedDiskQuotaStopsCaptureTruthfullyAndPreservesCommittedPrefix()
    {
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: null,
            framesPerSecond: 0,
            tickStepUs: 5_000,
            heartbeatEveryFrames: 200);

        var options = new RecordingOptions
        {
            BatchRecordLimit = 64,
            MaxBatchAge = TimeSpan.FromMilliseconds(20),
            CleanupDeadline = TimeSpan.FromSeconds(2),
            LogicalStorageQuotaBytes = 256 * 1024, // 256 KiB quota (allows initial batches, then trips)
        };

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        var totalWatch = Stopwatch.StartNew();
        PassiveCanCaptureResult result = await PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-disk-quota",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            cleanupDeadline: TimeSpan.FromSeconds(2),
            recordingOptions: options).WaitAsync(TimeSpan.FromSeconds(10));
        totalWatch.Stop();

        Assert.That(result.Recording.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.GreaterThan(0));
        Assert.That(result.Recording.FailureDetail, Does.Contain("quota").IgnoreCase);

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-disk-quota");
        ledger.Reconcile(reopened, expectComplete: false, expectedFrameCount: null, expectedOutcome: OperationalOutcome.Faulted);

        TestContext.Out.WriteLine(
            $"[SB10-DiskQuota] committedObs={result.Recording.CommittedObservationCount} " +
            $"elapsedMs={totalWatch.Elapsed.TotalMilliseconds:F2} completeness={result.Recording.Completeness} " +
            $"detail={result.Recording.FailureDetail}");
    }

    [Test]
    [Explicit("Real-time 60s @ 200 fps nominal benchmark (12,000 frames)")]
    public async Task ExplicitRealTimeNominal60sAt200FpsBenchmark()
    {
        const int targetFrames = 12_000;
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 200,
            tickStepUs: 5_000,
            heartbeatEveryFrames: 200);

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromMinutes(2));

        long memBefore = GC.GetTotalMemory(true);
        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-explicit-60s-200fps",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromSeconds(75));
        if (completed == runTask)
        {
            PassiveCanCaptureResult early = await runTask;
            Assert.Fail($"Capture ended before all {targetFrames} frames were emitted: {early.Recording.OperationalOutcome} - {early.Recording.FailureDetail}");
        }

        var stopWatch = Stopwatch.StartNew();
        stopCts.Cancel();
        PassiveCanCaptureResult result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
        stopWatch.Stop();

        long memAfter = GC.GetTotalMemory(true);
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-explicit-60s-200fps");
        ledger.Reconcile(reopened, expectComplete: true, expectedFrameCount: targetFrames);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        TestContext.Out.WriteLine(
            $"[SB10-Explicit-60s-200fps] frames={targetFrames} stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} " +
            $"commitP50={commitStats.P50:F2}ms commitP95={commitStats.P95:F2}ms commitP99={commitStats.P99:F2}ms " +
            $"memDelta={(memAfter - memBefore) / (1024.0 * 1024.0):F2}MiB");
    }

    [Test]
    [Explicit("1-hour synthetic soak @ 200 fps with bounded disk quota (64 MiB)")]
    public async Task ExplicitOneHourSyntheticSoakWithBoundedDiskQuota()
    {
        const int targetFrames = 720_000; // 3,600 s * 200 fps
        var ledger = new CanSequenceLedger();
        var baseStore = new SqliteSessionStore(_workspace);
        var measuringStore = new MeasuringSessionStore(baseStore);

        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: 200,
            tickStepUs: 5_000,
            heartbeatEveryFrames: 200);

        var options = new RecordingOptions
        {
            LogicalStorageQuotaBytes = 64L * 1024 * 1024, // 64 MiB bounded quota
        };

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromMinutes(65));

        long memBefore = GC.GetTotalMemory(true);
        Task<PassiveCanCaptureResult> runTask = PassiveCanCaptureWorkflow.RunAsync(
            duplex,
            measuringStore,
            "sb10-explicit-1h-soak",
            bitrateBps: 500_000,
            busId: 1,
            closeTransport: duplex.Dispose,
            captureStopToken: stopCts.Token,
            hardAbortToken: abortCts.Token,
            recordingOptions: options);

        Task completed = await Task.WhenAny(duplex.AllTargetFramesEmitted, runTask).WaitAsync(TimeSpan.FromMinutes(62));

        var stopWatch = Stopwatch.StartNew();
        PassiveCanCaptureResult result;
        if (completed == duplex.AllTargetFramesEmitted)
        {
            stopCts.Cancel();
            result = await runTask.WaitAsync(TimeSpan.FromSeconds(10));
            stopWatch.Stop();
            Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
            Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        }
        else
        {
            result = await runTask;
            stopWatch.Stop();
            Assert.That(result.Recording.Completeness, Is.Not.EqualTo(CompletenessStatus.Complete));
            Assert.That(result.Recording.CommittedObservationCount, Is.GreaterThan(0));
            Assert.That(result.Recording.FailureDetail, Does.Contain("quota").IgnoreCase);
        }

        long memAfter = GC.GetTotalMemory(true);
        Assert.That(stopWatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)));

        AssembledEvidenceSession reopened = await baseStore.ReadCommittedSessionAsync("sb10-explicit-1h-soak");
        ledger.Reconcile(
            reopened,
            expectComplete: result.Recording.Completeness == CompletenessStatus.Complete,
            expectedFrameCount: result.Recording.CommittedObservationCount);

        LatencyStats commitStats = LatencyStats.Compute(measuringStore.CommitLatenciesMs);
        TestContext.Out.WriteLine(
            $"[SB10-Explicit-1h-Soak] committed={result.Recording.CommittedObservationCount} " +
            $"stopMs={stopWatch.Elapsed.TotalMilliseconds:F2} commitP95={commitStats.P95:F2}ms " +
            $"memDelta={(memAfter - memBefore) / (1024.0 * 1024.0):F2}MiB");
    }

    /// <summary>A 500 kbit/s car network at its fullest, for as long as one listening session lasts.</summary>
    [Test]
    [Explicit("Real-time 60 s at 3,800 frames/s (228,000 frames)")]
    public Task FullBusRateForOneListeningSessionLosesNothing() => RunAtRateAsync(3_800, 228_000, "car36-full-60s");

    [Test]
    [Explicit("Real-time 10 min at 2,000 frames/s (1,200,000 frames)")]
    public Task HalfBusRateForTenMinutesLosesNothing() => RunAtRateAsync(2_000, 1_200_000, "car36-half-10min");

    private async Task RunAtRateAsync(int framesPerSecond, int targetFrames, string sessionId)
    {
        var ledger = new CanSequenceLedger(keepFrames: false);
        var store = new SqliteSessionStore(_workspace);
        var measuring = new MeasuringSessionStore(store);
        int seconds = targetFrames / framesPerSecond;

        // The device keeps at most 2,048 frames and its USB buffer 16 KiB; anything the PC is too slow for is dropped.
        using var duplex = new DeterministicCanDuplexStream(
            ledger,
            targetFrames: targetFrames,
            framesPerSecond: framesPerSecond,
            tickStepUs: (ulong)(1_000_000 / framesPerSecond),
            heartbeatEveryFrames: framesPerSecond,
            deviceRingCapacity: 2_048,
            pipePauseThresholdBytes: 16 * 1024);

        using var stopCts = new CancellationTokenSource();
        using var abortCts = new CancellationTokenSource(TimeSpan.FromSeconds((seconds * 2) + 60));
        var wall = Stopwatch.StartNew();
        Task<PassiveCanCaptureResult> run = PassiveCanCaptureWorkflow.RunAsync(
            duplex, measuring, sessionId, bitrateBps: 500_000, busId: 1,
            closeTransport: duplex.Dispose, captureStopToken: stopCts.Token, hardAbortToken: abortCts.Token);

        await Task.WhenAny(duplex.AllTargetFramesEmitted, run).WaitAsync(TimeSpan.FromSeconds((seconds * 2) + 30));
        double emitSeconds = wall.Elapsed.TotalSeconds;
        var stop = Stopwatch.StartNew();
        stopCts.Cancel();
        PassiveCanCaptureResult result = await run.WaitAsync(TimeSpan.FromSeconds(30));
        stop.Stop();

        var databaseBytes = new DirectoryInfo(_workspace).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        LatencyStats commits = LatencyStats.Compute(measuring.CommitLatenciesMs);
        TestContext.Progress.WriteLine(
            $"[CAR36 {framesPerSecond} fps] emitted={ledger.EmittedCount} dropped={ledger.DroppedCount} " +
            $"committed={result.Recording.CommittedObservationCount} emitSeconds={emitSeconds:F1} peakRing={duplex.PeakRingWatermark} " +
            $"stopMs={stop.Elapsed.TotalMilliseconds:F0} commitP95={commits.P95:F1}ms commitMax={commits.Max:F1}ms " +
            $"databaseMiB={databaseBytes / 1048576.0:F0} outcome={result.Recording.OperationalOutcome} " +
            $"completeness={result.Recording.Completeness} {result.Recording.FailureDetail}");

        Assert.That(ledger.DroppedCount, Is.Zero);
        Assert.That(result.Recording.CommittedObservationCount, Is.EqualTo(targetFrames));
        Assert.That(result.Recording.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(emitSeconds, Is.LessThan(seconds * 1.05), "The sender itself must have kept the rate.");

        // Every frame found again after reopening, read as a stream.
        await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId);
        uint next = 1;
        await foreach (AssembledRecord record in reader.ReadRecordsAsync())
        {
            if (record.Kind == RecordKind.RawBytes)
            {
                uint seq = BinaryPrimitives.ReadUInt32LittleEndian(CanRawEnvelopeV1.Decode(record.RawPayload!).Data.AsSpan()[..4]);
                if (seq != next)
                {
                    Assert.Fail($"Expected frame {next}, found {seq}.");
                }

                next++;
            }
        }

        Assert.That(next - 1, Is.EqualTo((uint)targetFrames));

        // The very last frames can be shown, not only the first block the view starts with.
        var open = Stopwatch.StartNew();
        await using ICommittedEvidenceReader again = await store.OpenTerminalSnapshotAsync(sessionId);
        CanFrameProjection end = await CanFrameProjection.BuildAsync(again, new CanFrameProjectionOptions { FirstRetainedRow = targetFrames - 100 });
        TestContext.Progress.WriteLine($"[CAR36 {framesPerSecond} fps] readLastPartSeconds={open.Elapsed.TotalSeconds:F1}");
        Assert.That(end.Rows, Has.Count.EqualTo(100));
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

    private sealed class CanSequenceLedger(bool keepFrames = true)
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
                if (keepFrames)
                {
                    _frames[frameSeq] = (canId, dlc, payload, admitted);
                }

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
                Assert.That(record.RawPayload!.FormatId, Is.EqualTo(CanRawEnvelopeV1.FormatId));
                CanRawEnvelopeV1 env = CanRawEnvelopeV1.Decode(record.RawPayload);
                Assert.That(env.Data.Length, Is.EqualTo(8));

                uint frameSeq = BinaryPrimitives.ReadUInt32LittleEndian(env.Data.AsSpan()[..4]);
                uint complement = BinaryPrimitives.ReadUInt32LittleEndian(env.Data.AsSpan()[4..8]);
                Assert.That(complement, Is.EqualTo(~frameSeq), $"Payload integrity mismatch at seq {frameSeq}");

                lock (_gate)
                {
                    Assert.That(_frames.TryGetValue(frameSeq, out var expected), Is.True, $"Unknown seq {frameSeq} in SQLite");
                    Assert.That(expected.Admitted, Is.True, $"Dropped seq {frameSeq} appeared in SQLite");
                    Assert.That(env.CanId, Is.EqualTo(expected.CanId));
                    Assert.That(env.Dlc, Is.EqualTo(expected.Dlc));
                    Assert.That(env.Data.ToArray(), Is.EqualTo(expected.Payload));
                }

                observedSeqs.Add(frameSeq);
            }

            for (int i = 1; i < observedSeqs.Count; i++)
            {
                Assert.That(observedSeqs[i], Is.GreaterThan(observedSeqs[i - 1]), "Out-of-order or duplicate CAN sequence in SQLite");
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
                    Assert.That(observedSeqs[i], Is.EqualTo((uint)(i + 1)), $"Gap at index {i}");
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
            int deviceRingCapacity = 0,
            long? pipePauseThresholdBytes = null,
            int? forceDisconnectAfterFrames = null)
        {
            _ledger = ledger;
            _targetFrames = targetFrames;
            _framesPerSecond = framesPerSecond;
            _tickStepUs = tickStepUs;
            _heartbeatEveryFrames = heartbeatEveryFrames;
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
                        uint canId = 0x100U + (uint)((frameSeq - 1) % 16);
                        byte[] payload = new byte[8];
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(0, 4), frameSeq);
                        BinaryPrimitives.WriteUInt32LittleEndian(payload.AsSpan(4, 4), ~frameSeq);

                        if (_deviceRingCapacity > 0 && ring.Count >= _deviceRingCapacity)
                        {
                            // Drop oldest/newest overflow in simulated device ring before host admission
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

                    // Drain ring to host pipe; if pipe is backpressured and ring capacity is bounded, simulate real-time producer pressure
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
                        // While pipe is paused by slow SQLite sink, simulate incoming frames overflowing the device ring
                        while (!flushTask.IsCompleted && !_stopSignal.IsCancellationRequested)
                        {
                            await Task.Delay(2, _stopSignal.Token).ConfigureAwait(false);
                            long due = _framesPerSecond > 0 ? (long)(rateClock.Elapsed.TotalSeconds * _framesPerSecond) - generated : 16;
                            if (_targetFrames.HasValue)
                            {
                                due = Math.Min(due, _targetFrames.Value - generated);
                            }

                            for (long k = 0; k < due && !_stopSignal.IsCancellationRequested; k++)
                            {
                                frameSeq++;
                                generated++;
                                deviceTickUs += _tickStepUs;
                                uint canId = 0x100U + (uint)((frameSeq - 1) % 16);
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
                    // Wait for Stop signal after emitting all target frames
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
                // Flush any remaining ring items on stop, then emit closing heartbeat + TerminalComplete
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
