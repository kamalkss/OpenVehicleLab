using System.Collections.Immutable;
using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Lifecycle;

namespace OpenVehicleLab.Desktop.Tests.Lifecycle;

[TestFixture]
public sealed class AcquisitionLifecycleControllerTests
{
    private static readonly ElmApprovedOperation[] DefaultTestOps =
    [
        ElmOperationPolicy.PolledMeasurementOperations.First(static op => op.WireCommand == "010C"),
    ];

    [Test]
    public async Task ShutdownWhileConnectingCancelsConnectAndCompletesWithinBudget()
    {
        var connectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeAcquisitionSessionRunner
        {
            ConnectHandler = async ct =>
            {
                connectEntered.TrySetResult();
                var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration reg = ct.Register(() => never.TrySetCanceled(ct));
                await never.Task.ConfigureAwait(false);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        Task connectTask = controller.ConnectAsync();
        await connectEntered.Task.ConfigureAwait(false);

        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Connecting));

        AcquisitionShutdownOutcome outcome = await controller.ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        Assert.That(outcome.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Connecting));
        Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(outcome.CompletedWithinBudget, Is.True);
        Assert.That(outcome.FinalizationConfirmed, Is.False);
        Assert.That(outcome.RequiresRecoveryInspection, Is.False);
        Assert.That(runner.DisposeCount, Is.EqualTo(1));

        Assert.ThrowsAsync<TaskCanceledException>(async () => await connectTask.ConfigureAwait(false));
    }

    [Test]
    public async Task ShutdownWhileStartingCancelsStartupAndCompletesWithinBudget()
    {
        var startingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, _, _, _, _, onPhase, _, ct) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                startingEntered.TrySetResult();
                var never = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration reg = ct.Register(() => never.TrySetCanceled(ct));
                await never.Task.ConfigureAwait(false);
                throw new InvalidOperationException("Unreachable");
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        Task startTask = controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "start-shutdown-1",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 5);

        await startingEntered.Task.ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Starting));

        AcquisitionShutdownOutcome outcome = await controller.ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        Assert.That(outcome.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Starting));
        Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(outcome.CompletedWithinBudget, Is.True);
        Assert.That(outcome.RequiresRecoveryInspection, Is.False);
        Assert.That(runner.DisposeCount, Is.EqualTo(1));

        Assert.ThrowsAsync<TaskCanceledException>(async () => await startTask.ConfigureAwait(false));
    }

    [Test]
    public async Task ShutdownDuringRecordingStopsDrainsFinalizesAndDisposesCleanly()
    {
        var recordingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, _, ct) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                recordingEntered.TrySetResult();

                var stopSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration reg = ct.Register(() => stopSignal.TrySetResult());
                await stopSignal.Task.ConfigureAwait(false);

                onPhase(AcquisitionLifecycleState.Draining);
                onPhase(AcquisitionLifecycleState.Finalizing);
                return CreateConfirmedResult(sessionId, OperationalOutcome.Cancelled);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "rec-during-shutdown",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 10);

        await recordingEntered.Task.ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Recording));

        AcquisitionShutdownOutcome outcome = await controller.ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);

        Assert.That(outcome.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Recording));
        Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(outcome.CompletedWithinBudget, Is.True);
        Assert.That(outcome.FinalizationConfirmed, Is.True);
        Assert.That(outcome.RequiresRecoveryInspection, Is.False);
        Assert.That(outcome.SessionId, Is.EqualTo("rec-during-shutdown"));
        Assert.That(outcome.RecordingResult?.SessionId, Is.EqualTo("rec-during-shutdown"));
        Assert.That(runner.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ShutdownDuringFinalizingWaitsForFinalizationWithinBudgetBeforeDisposing()
    {
        var finalizingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finalizingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, _, _) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                onPhase(AcquisitionLifecycleState.Draining);
                onPhase(AcquisitionLifecycleState.Finalizing);
                finalizingEntered.TrySetResult();
                await finalizingGate.Task.ConfigureAwait(false);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "finalizing-shutdown",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 2);

        await finalizingEntered.Task.ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Finalizing));

        Task<AcquisitionShutdownOutcome> shutdownTask = controller.ShutdownAsync(TimeSpan.FromSeconds(5));
        await Task.Yield();
        Assert.That(shutdownTask.IsCompleted, Is.False);

        finalizingGate.TrySetResult();
        AcquisitionShutdownOutcome outcome = await shutdownTask.ConfigureAwait(false);

        Assert.That(outcome.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Finalizing));
        Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(outcome.CompletedWithinBudget, Is.True);
        Assert.That(outcome.FinalizationConfirmed, Is.True);
        Assert.That(outcome.RequiresRecoveryInspection, Is.False);
        Assert.That(runner.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task RepeatedAndConcurrentStopRequestsAreIdempotentAndShareInFlightStop()
    {
        var stopObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseStop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, _, ct) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);

                using CancellationTokenRegistration reg = ct.Register(() => stopObserved.TrySetResult());
                await stopObserved.Task.ConfigureAwait(false);
                onPhase(AcquisitionLifecycleState.Draining);
                await releaseStop.Task.ConfigureAwait(false);
                onPhase(AcquisitionLifecycleState.Finalizing);
                return CreateConfirmedResult(sessionId, OperationalOutcome.Cancelled);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "idempotent-stop",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 5);

        Task<RecordingResult?> stop1 = controller.StopRecordingAsync();
        Task<RecordingResult?> stop2 = controller.StopRecordingAsync();
        Task<RecordingResult?> stop3 = controller.StopRecordingAsync();

        await stopObserved.Task.ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Stopping).Or.EqualTo(AcquisitionLifecycleState.Draining));
        Assert.That(runner.RunRecordingInvocationCount, Is.EqualTo(1));

        releaseStop.TrySetResult();
        RecordingResult?[] results = await Task.WhenAll(stop1, stop2, stop3).ConfigureAwait(false);

        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Completed));
        Assert.That(results[0], Is.Not.Null);
        Assert.That(results[1], Is.SameAs(results[0]));
        Assert.That(results[2], Is.SameAs(results[0]));

        RecordingResult? postStop = await controller.StopRecordingAsync().ConfigureAwait(false);
        Assert.That(postStop, Is.SameAs(results[0]));
    }

    [Test]
    public async Task DetachUiDuringRecordingDoesNotStopActiveRecordingAndSuppressesUiCallbacks()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<ElmAcquisitionObservation>? capturedObservationSink = null;
        CancellationToken capturedRunToken = default;

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, onObservation, ct) =>
            {
                capturedObservationSink = onObservation;
                capturedRunToken = ct;
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await gate.Task.ConfigureAwait(false);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        var uiObservations = new List<ElmAcquisitionObservation>();
        var uiSnapshots = new List<AcquisitionLifecycleSnapshot>();
        controller.ObservationReceived += uiObservations.Add;
        controller.SnapshotChanged += uiSnapshots.Add;

        controller.AttachUi();
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "detach-keeps-running",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 5);

        Assert.That(capturedObservationSink, Is.Not.Null);
        capturedObservationSink!(CreateSampleObservation(ticks: 100, rpm: 1000));
        Assert.That(uiObservations, Has.Count.EqualTo(1));

        int snapshotsBeforeDetach = uiSnapshots.Count;
        controller.DetachUi();

        Assert.That(controller.IsUiAttached, Is.False);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Recording));
        Assert.That(capturedRunToken.IsCancellationRequested, Is.False);

        capturedObservationSink!(CreateSampleObservation(ticks: 200, rpm: 1200));
        capturedObservationSink!(CreateSampleObservation(ticks: 300, rpm: 1400));

        Assert.That(uiObservations, Has.Count.EqualTo(1));
        Assert.That(uiSnapshots, Has.Count.EqualTo(snapshotsBeforeDetach));
        Assert.That(controller.GetSnapshot().ObservationCount, Is.EqualTo(3));

        gate.TrySetResult();
        await controller.StopRecordingAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task AttachUiAfterDetachedRecordingProgressResyncsSnapshotAndResumesLiveEvents()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<ElmAcquisitionObservation>? capturedObservationSink = null;

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, onObservation, _) =>
            {
                capturedObservationSink = onObservation;
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await gate.Task.ConfigureAwait(false);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        var uiObservations = new List<ElmAcquisitionObservation>();
        controller.ObservationReceived += uiObservations.Add;

        controller.AttachUi();
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "reattach-sync",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 5);

        controller.DetachUi();
        capturedObservationSink!(CreateSampleObservation(ticks: 100, rpm: 900));
        capturedObservationSink!(CreateSampleObservation(ticks: 200, rpm: 1100));
        capturedObservationSink!(CreateDtcObservation(ticks: 250, "P0171"));
        Assert.That(uiObservations, Is.Empty);

        AcquisitionLifecycleSnapshot reattached = controller.AttachUi();

        Assert.That(reattached.IsUiAttached, Is.True);
        Assert.That(reattached.State, Is.EqualTo(AcquisitionLifecycleState.Recording));
        Assert.That(reattached.ObservationCount, Is.EqualTo(3));
        Assert.That(reattached.RecentObservations, Has.Length.EqualTo(3));
        Assert.That(reattached.CapturedDtcLabels, Has.Length.EqualTo(1));
        Assert.That(reattached.CapturedDtcLabels[0], Does.Contain("P0171"));

        capturedObservationSink!(CreateSampleObservation(ticks: 300, rpm: 1500));
        Assert.That(uiObservations, Has.Count.EqualTo(1));
        Assert.That(uiObservations[0].RelativeTimestampTicks, Is.EqualTo(300));

        gate.TrySetResult();
        await controller.StopRecordingAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task LateCallbacksFromSupersededOrDisposedGenerationAreSuppressed()
    {
        Action<AcquisitionLifecycleState>? gen1Phase = null;
        Action<ElmAcquisitionObservation>? gen1Obs = null;
        Action<AcquisitionLifecycleState>? gen2Phase = null;
        Action<ElmAcquisitionObservation>? gen2Obs = null;
        var gen2Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int runIndex = 0;

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, onObservation, _) =>
            {
                int current = Interlocked.Increment(ref runIndex);
                if (current == 1)
                {
                    gen1Phase = onPhase;
                    gen1Obs = onObservation;
                    onPhase(AcquisitionLifecycleState.Starting);
                    onPhase(AcquisitionLifecycleState.Recording);
                    onObservation(CreateSampleObservation(ticks: 100, rpm: 800));
                    return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
                }

                gen2Phase = onPhase;
                gen2Obs = onObservation;
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await gen2Gate.Task.ConfigureAwait(false);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        var uiObservations = new List<ElmAcquisitionObservation>();
        var uiStates = new List<AcquisitionLifecycleState>();
        controller.ObservationReceived += uiObservations.Add;
        controller.SnapshotChanged += snap => uiStates.Add(snap.State);
        controller.AttachUi();

        // Generation 1 completes naturally
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "gen-1",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 1);
        await controller.StopRecordingAsync().ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Completed));

        int obsAfterGen1 = uiObservations.Count;
        int statesAfterGen1 = uiStates.Count;

        // Late callback after generation 1 completed (before generation 2 starts)
        gen1Obs!(CreateSampleObservation(ticks: 999, rpm: 9999));
        gen1Phase!(AcquisitionLifecycleState.Recording);
        Assert.That(uiObservations, Has.Count.EqualTo(obsAfterGen1));
        Assert.That(uiStates, Has.Count.EqualTo(statesAfterGen1));
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Completed));

        // Generation 2 starts
        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "gen-2",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 1);

        int obsAtGen2Start = uiObservations.Count;
        int statesAtGen2Start = uiStates.Count;

        // Superseded generation 1 callbacks invoked during active generation 2
        gen1Obs!(CreateSampleObservation(ticks: 1111, rpm: 5000));
        gen1Phase!(AcquisitionLifecycleState.Finalizing);

        Assert.That(uiObservations, Has.Count.EqualTo(obsAtGen2Start));
        Assert.That(uiStates, Has.Count.EqualTo(statesAtGen2Start));
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Recording));
        Assert.That(controller.GetSnapshot().ObservationCount, Is.EqualTo(0));

        gen2Gate.TrySetResult();
        await controller.StopRecordingAsync().ConfigureAwait(false);
        await controller.DisposeAsync().ConfigureAwait(false);

        int obsAfterDispose = uiObservations.Count;
        int statesAfterDispose = uiStates.Count;

        // Late callbacks after disposal
        gen2Obs!(CreateSampleObservation(ticks: 2222, rpm: 6000));
        gen2Phase!(AcquisitionLifecycleState.Draining);

        Assert.That(uiObservations, Has.Count.EqualTo(obsAfterDispose));
        Assert.That(uiStates, Has.Count.EqualTo(statesAfterDispose));
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Disposed));
    }

    [Test]
    public async Task BackgroundWorkerFailureTransitionsToFaultedWithoutUnobservedException()
    {
        var faultedObserved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, _, _, _, _, onPhase, _, _) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await failGate.Task.ConfigureAwait(false);
                throw new InvalidOperationException("Simulated background SQLite failure");
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        controller.SnapshotChanged += snap =>
        {
            if (snap.State == AcquisitionLifecycleState.Faulted)
            {
                faultedObserved.TrySetResult();
            }
        };
        controller.AttachUi();

        await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "worker-fault",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 2);

        failGate.TrySetResult();
        await faultedObserved.Task.ConfigureAwait(false);

        AcquisitionLifecycleSnapshot snapshot = controller.GetSnapshot();
        Assert.That(snapshot.State, Is.EqualTo(AcquisitionLifecycleState.Faulted));
        Assert.That(snapshot.LastError, Is.EqualTo("Simulated background SQLite failure"));

        RecordingResult? stopResult = await controller.StopRecordingAsync().ConfigureAwait(false);
        Assert.That(stopResult, Is.Null);
    }

    [Test]
    public async Task CancellationDuringShutdownHandlesWorkerCancellationAndCallerWaitCancellation()
    {
        // Part A: Worker cancels cleanly with OperationCanceledException during ShutdownAsync
        var recordingStartedA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runnerA = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, _, _, _, _, onPhase, _, ct) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                recordingStartedA.TrySetResult();
                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using CancellationTokenRegistration reg = ct.Register(() => tcs.TrySetCanceled(ct));
                await tcs.Task.ConfigureAwait(false);
                throw new InvalidOperationException("Unreachable");
            },
        };

        await using var controllerA = new AcquisitionLifecycleController(runnerA);
        await controllerA.StartRecordingAsync(DefaultTestOps, "C:\\ws", "cancel-a", TimeSpan.FromMilliseconds(50), 3);
        await recordingStartedA.Task.ConfigureAwait(false);

        AcquisitionShutdownOutcome outcomeA = await controllerA.ShutdownAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
        Assert.That(outcomeA.CompletedWithinBudget, Is.True);
        Assert.That(outcomeA.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(outcomeA.RequiresRecoveryInspection, Is.False);

        // Part B: Caller-supplied shutdown CancellationToken cancels while worker is still blocked
        var workerHold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runnerB = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, _, _, _, _, onPhase, _, _) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await workerHold.Task.ConfigureAwait(false);
                return CreateConfirmedResult("cancel-b", OperationalOutcome.StoppedNormally);
            },
        };

        await using var controllerB = new AcquisitionLifecycleController(runnerB);
        await controllerB.StartRecordingAsync(DefaultTestOps, "C:\\ws", "cancel-b", TimeSpan.FromMilliseconds(50), 3);

        using var callerCts = new CancellationTokenSource();
        callerCts.Cancel();
        AcquisitionShutdownOutcome outcomeB = await controllerB
            .ShutdownAsync(TimeSpan.FromSeconds(10), callerCts.Token)
            .ConfigureAwait(false);

        Assert.That(outcomeB.CompletedWithinBudget, Is.False);
        Assert.That(outcomeB.FinalizationConfirmed, Is.False);
        Assert.That(outcomeB.RequiresRecoveryInspection, Is.True);
        Assert.That(outcomeB.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));

        workerHold.TrySetResult();
        await runnerB.DisposedSignal.Task.ConfigureAwait(false);
        Assert.That(runnerB.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task ShutdownTimeoutWithNonCooperativeWorkerReturnsRequiresRecoveryInspectionAndObservesLateFault()
    {
        var stuckWorkerTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new FakeAcquisitionSessionRunner
        {
            IsConnectedState = true,
            AdapterStateValue = ElmAcquisitionState.Ready,
            RunHandler = async (_, _, _, _, _, _, onPhase, _, _) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await stuckWorkerTcs.Task.ConfigureAwait(false);
                return CreateConfirmedResult("stuck", OperationalOutcome.StoppedNormally);
            },
        };

        var unobservedExceptions = new List<Exception>();
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (_, e) =>
        {
            lock (unobservedExceptions)
            {
                unobservedExceptions.Add(e.Exception);
            }

            e.SetObserved();
        };

        TaskScheduler.UnobservedTaskException += handler;
        try
        {
            var controller = new AcquisitionLifecycleController(runner);
            await controller.StartRecordingAsync(
                DefaultTestOps,
                "C:\\synthetic-ws",
                "non-cooperative",
                TimeSpan.FromMilliseconds(50),
                maxCycles: 5);

            AcquisitionShutdownOutcome outcome = await controller.ShutdownAsync(TimeSpan.FromMilliseconds(25)).ConfigureAwait(false);

            Assert.That(outcome.StateAtShutdownStart, Is.EqualTo(AcquisitionLifecycleState.Recording));
            Assert.That(outcome.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
            Assert.That(outcome.CompletedWithinBudget, Is.False);
            Assert.That(outcome.FinalizationConfirmed, Is.False);
            Assert.That(outcome.RequiresRecoveryInspection, Is.True);
            Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Disposed));

            // Fault the non-cooperative worker late and ensure deferred cleanup observes it cleanly.
            stuckWorkerTcs.TrySetException(new IOException("Late non-cooperative worker failure"));
            await runner.DisposedSignal.Task.ConfigureAwait(false);

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            lock (unobservedExceptions)
            {
                Assert.That(unobservedExceptions, Is.Empty);
            }
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= handler;
        }
    }

    [Test]
    public async Task DisposeAsyncIsIdempotentAndRejectsPostDisposalOperations()
    {
        var runner = new FakeAcquisitionSessionRunner();
        var controller = new AcquisitionLifecycleController(runner);

        await controller.DisposeAsync().ConfigureAwait(false);
        await controller.DisposeAsync().ConfigureAwait(false);
        AcquisitionShutdownOutcome secondShutdown = await controller.ShutdownAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);

        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(secondShutdown.FinalState, Is.EqualTo(AcquisitionLifecycleState.Disposed));
        Assert.That(runner.DisposeCount, Is.EqualTo(1));

        Assert.ThrowsAsync<ObjectDisposedException>(async () => await controller.ConnectAsync().ConfigureAwait(false));
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await controller.DisconnectAsync().ConfigureAwait(false));
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await controller.StopRecordingAsync().ConfigureAwait(false));
        Assert.ThrowsAsync<ObjectDisposedException>(async () => await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\synthetic-ws",
            "post-dispose",
            TimeSpan.FromMilliseconds(50),
            maxCycles: 1).ConfigureAwait(false));
        Assert.Throws<ObjectDisposedException>(() => controller.AttachUi());

        // DetachUi remains safe on closing view teardown even after disposal.
        Assert.DoesNotThrow(() => controller.DetachUi());
    }

    [Test]
    public async Task RepeatedStartStopCyclesAcrossGenerationsIncrementGenerationAndIsolateSessionState()
    {
        var stopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int cycle = 0;

        var runner = new FakeAcquisitionSessionRunner
        {
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, onObservation, ct) =>
            {
                int current = Interlocked.Increment(ref cycle);
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);

                if (current == 1)
                {
                    onObservation(CreateSampleObservation(ticks: 100, rpm: 900));
                    onObservation(CreateSampleObservation(ticks: 200, rpm: 950));
                    using CancellationTokenRegistration reg = ct.Register(() => stopGate.TrySetResult());
                    await stopGate.Task.ConfigureAwait(false);
                    onPhase(AcquisitionLifecycleState.Draining);
                    onPhase(AcquisitionLifecycleState.Finalizing);
                    return CreateConfirmedResult(sessionId, OperationalOutcome.Cancelled);
                }

                onObservation(CreateSampleObservation(ticks: 50, rpm: 1200));
                onPhase(AcquisitionLifecycleState.Draining);
                onPhase(AcquisitionLifecycleState.Finalizing);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        await controller.ConnectAsync().ConfigureAwait(false);
        long connectGeneration = controller.Generation;
        Assert.That(connectGeneration, Is.EqualTo(1));
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Idle));

        // Cycle 1: explicit StopRecordingAsync
        await controller.StartRecordingAsync(DefaultTestOps, "C:\\ws", "s1", TimeSpan.FromMilliseconds(50), 10);
        Assert.That(controller.Generation, Is.EqualTo(2));
        RecordingResult? r1 = await controller.StopRecordingAsync().ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Completed));
        Assert.That(r1?.SessionId, Is.EqualTo("s1"));
        Assert.That(controller.GetSnapshot().ObservationCount, Is.EqualTo(2));

        // Cycle 2: natural completion resets previous observation buffer
        var cycle2Completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.SnapshotChanged += snap =>
        {
            if (snap.Generation == 3 && snap.State == AcquisitionLifecycleState.Completed)
            {
                cycle2Completed.TrySetResult();
            }
        };
        controller.AttachUi();
        await controller.StartRecordingAsync(DefaultTestOps, "C:\\ws", "s2", TimeSpan.FromMilliseconds(50), 2);
        await cycle2Completed.Task.ConfigureAwait(false);

        AcquisitionLifecycleSnapshot snap2 = controller.GetSnapshot();
        Assert.That(snap2.Generation, Is.EqualTo(3));
        Assert.That(snap2.State, Is.EqualTo(AcquisitionLifecycleState.Completed));
        Assert.That(snap2.LastResult?.SessionId, Is.EqualTo("s2"));
        Assert.That(snap2.ObservationCount, Is.EqualTo(1));

        await controller.DisconnectAsync().ConfigureAwait(false);
        Assert.That(controller.State, Is.EqualTo(AcquisitionLifecycleState.Idle));
        Assert.That(controller.GetSnapshot().IsConnected, Is.False);
    }

    [Test]
    public async Task OverlappingConnectOrStartRequestsAreRejected()
    {
        var connectEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var connectGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recordingGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var runner = new FakeAcquisitionSessionRunner
        {
            ConnectHandler = async _ =>
            {
                connectEntered.TrySetResult();
                await connectGate.Task.ConfigureAwait(false);
            },
            RunHandler = async (_, _, sessionId, _, _, _, onPhase, _, _) =>
            {
                onPhase(AcquisitionLifecycleState.Starting);
                onPhase(AcquisitionLifecycleState.Recording);
                await recordingGate.Task.ConfigureAwait(false);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            },
        };

        await using var controller = new AcquisitionLifecycleController(runner);
        Task connectTask = controller.ConnectAsync();
        await connectEntered.Task.ConfigureAwait(false);

        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.ConnectAsync().ConfigureAwait(false));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\ws",
            "overlap",
            TimeSpan.FromMilliseconds(50),
            1).ConfigureAwait(false));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.StopRecordingAsync().ConfigureAwait(false));

        connectGate.TrySetResult();
        await connectTask.ConfigureAwait(false);

        // Already connected -> second ConnectAsync rejected
        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.ConnectAsync().ConfigureAwait(false));

        await controller.StartRecordingAsync(DefaultTestOps, "C:\\ws", "overlap-rec", TimeSpan.FromMilliseconds(50), 2);
        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.StartRecordingAsync(
            DefaultTestOps,
            "C:\\ws",
            "overlap-rec-2",
            TimeSpan.FromMilliseconds(50),
            2).ConfigureAwait(false));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await controller.DisconnectAsync().ConfigureAwait(false));

        recordingGate.TrySetResult();
        await controller.StopRecordingAsync().ConfigureAwait(false);
    }

    [Test]
    public async Task ElmAcquisitionSessionRunnerConnectsRecordsAndFinalizesOfflineSqliteSession()
    {
        string tempWorkspace = Path.Combine(Path.GetTempPath(), "ovl-d3-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var runner = new ElmAcquisitionSessionRunner();
            await using var controller = new AcquisitionLifecycleController(runner);
            var completedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            controller.AttachUi();
            controller.SnapshotChanged += snap =>
            {
                if (snap.State is AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted)
                {
                    completedTcs.TrySetResult();
                }
            };

            await controller.ConnectAsync().ConfigureAwait(false);
            AcquisitionLifecycleSnapshot connected = controller.GetSnapshot();
            Assert.That(connected.IsConnected, Is.True);
            Assert.That(connected.AdapterState, Is.EqualTo(ElmAcquisitionState.Ready));
            Assert.That(connected.DiscoveredSupportedPids, Is.Not.Empty);

            await controller.StartRecordingAsync(
                DefaultTestOps,
                tempWorkspace,
                "offline-elm-runner-test",
                TimeSpan.Zero,
                maxCycles: 2).ConfigureAwait(false);

            await completedTcs.Task.ConfigureAwait(false);

            AcquisitionLifecycleSnapshot finished = controller.GetSnapshot();
            Assert.That(finished.State, Is.EqualTo(AcquisitionLifecycleState.Completed));
            Assert.That(finished.LastResult, Is.Not.Null);
            Assert.That(finished.LastResult!.FinalizationConfirmed, Is.True);
            Assert.That(finished.LastResult.CommittedObservationCount, Is.GreaterThan(0));

            AcquisitionShutdownOutcome shutdown = await controller.ShutdownAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            Assert.That(shutdown.CompletedWithinBudget, Is.True);
            Assert.That(shutdown.FinalizationConfirmed, Is.True);
            Assert.That(shutdown.RequiresRecoveryInspection, Is.False);
        }
        finally
        {
            if (Directory.Exists(tempWorkspace))
            {
                Directory.Delete(tempWorkspace, recursive: true);
            }
        }
    }

    private static RecordingResult CreateConfirmedResult(string sessionId, OperationalOutcome outcome) =>
        new(
            sessionId,
            RuntimeSessionState.Finalized,
            outcome,
            outcome == OperationalOutcome.StoppedNormally ? CompletenessStatus.Complete : CompletenessStatus.Incomplete,
            outcome == OperationalOutcome.StoppedNormally ? [] : ["CancelledBeforeEnd", "UnknownTail"],
            CommittedCursor: 2,
            CommittedObservationCount: 2,
            CommittedQualityEventCount: 0,
            ClockSegmentCount: 1,
            KnownLostCount: 0,
            HasUnknownLoss: false,
            FailureDetail: null,
            FinalizationConfirmed: true,
            ConfirmedPersistedState: RuntimeSessionState.Finalized);

    private static ElmAcquisitionObservation CreateSampleObservation(long ticks, int rpm) =>
        new(
            DefaultTestOps[0],
            DateTimeOffset.UtcNow,
            ticks,
            "7E8",
            new DecodedDiagnosticMeasurement(
                "obd.engine_rpm",
                DiagnosticEntityKind.PhysicalSensor,
                "7E8",
                0x01,
                0x0C,
                FrameNumber: null,
                CapabilityAvailability.Supported,
                SampleValidity.Valid,
                "rpm",
                new FixedPointValue(rpm, 0),
                "410C0FA0",
                "obd-pid",
                "1.0",
                "1.0",
                FailureReason: null),
            [],
            ElmResponseStatus.Ok,
            DiagnosticQueryOutcome.PositiveResponse,
            "410C0FA0",
            IsDurablyConfirmed: false);

    private static ElmAcquisitionObservation CreateDtcObservation(long ticks, string code) =>
        new(
            ElmOperationPolicy.ReadStoredDtcs,
            DateTimeOffset.UtcNow,
            ticks,
            "7E8",
            Measurement: null,
            [new ParsedDiagnosticTroubleCode(
                [0x01, 0x71],
                "SAE-J2012",
                DtcNamespace.SaeJ2012Standard,
                code,
                "7E8",
                DtcStatusCategory.Stored,
                ProtocolStatusByte: null,
                FailureTypeByte: null,
                HasFreezeFrameReference: false,
                "430171",
                "obd-dtc",
                "1.0")],
            ElmResponseStatus.Ok,
            DiagnosticQueryOutcome.PositiveResponse,
            "430171",
            IsDurablyConfirmed: false);

    private sealed class FakeAcquisitionSessionRunner : IAcquisitionSessionRunner
    {
        private int _disposeCount;

        public TaskCompletionSource DisposedSignal { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Func<CancellationToken, Task>? ConnectHandler { get; init; }

        public Func<
            IReadOnlyList<ElmApprovedOperation>,
            string,
            string,
            TimeSpan,
            int,
            RecordingOptions,
            Action<AcquisitionLifecycleState>,
            Action<ElmAcquisitionObservation>,
            CancellationToken,
            Task<RecordingResult>>? RunHandler { get; init; }

        public ElmAcquisitionState AdapterStateValue { get; set; } = ElmAcquisitionState.Disconnected;

        public bool IsConnectedState { get; set; }

        public int RunRecordingInvocationCount { get; private set; }

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public ElmAcquisitionState AdapterState => AdapterStateValue;

        public bool IsConnected => IsConnectedState;

        public string AdapterIdentity => IsConnectedState ? "Fake ELM Simulator" : "(disconnected)";

        public string ProtocolDescription => IsConnectedState ? "ISO 15765-4" : "Unknown";

        public ImmutableHashSet<byte> DiscoveredSupportedPids { get; } = [0x0C];

        public ImmutableArray<ElmAcquisitionObservation> DiscoveryObservations { get; } = [];

        public string? LastError { get; set; }

        public async Task ConnectAsync(CancellationToken cancellationToken)
        {
            AdapterStateValue = ElmAcquisitionState.Connecting;
            if (ConnectHandler is not null)
            {
                await ConnectHandler(cancellationToken).ConfigureAwait(false);
            }

            IsConnectedState = true;
            AdapterStateValue = ElmAcquisitionState.Ready;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IsConnectedState = false;
            AdapterStateValue = ElmAcquisitionState.Disconnected;
            return Task.CompletedTask;
        }

        public async Task<RecordingResult> RunRecordingAsync(
            IReadOnlyList<ElmApprovedOperation> polledOperations,
            string workspaceRoot,
            string sessionId,
            TimeSpan pollInterval,
            int maxCycles,
            RecordingOptions recordingOptions,
            Action<AcquisitionLifecycleState> onPhaseChanged,
            Action<ElmAcquisitionObservation> onObservation,
            CancellationToken cancellationToken)
        {
            RunRecordingInvocationCount++;
            AdapterStateValue = ElmAcquisitionState.Recording;
            try
            {
                if (RunHandler is not null)
                {
                    return await RunHandler(
                        polledOperations,
                        workspaceRoot,
                        sessionId,
                        pollInterval,
                        maxCycles,
                        recordingOptions,
                        onPhaseChanged,
                        onObservation,
                        cancellationToken).ConfigureAwait(false);
                }

                onPhaseChanged(AcquisitionLifecycleState.Starting);
                onPhaseChanged(AcquisitionLifecycleState.Recording);
                onPhaseChanged(AcquisitionLifecycleState.Draining);
                onPhaseChanged(AcquisitionLifecycleState.Finalizing);
                return CreateConfirmedResult(sessionId, OperationalOutcome.StoppedNormally);
            }
            finally
            {
                AdapterStateValue = IsConnectedState ? ElmAcquisitionState.Ready : ElmAcquisitionState.Disconnected;
            }
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposeCount, 1) == 0)
            {
                IsConnectedState = false;
                AdapterStateValue = ElmAcquisitionState.Disconnected;
                DisposedSignal.TrySetResult();
            }

            return ValueTask.CompletedTask;
        }
    }
}
