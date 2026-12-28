using System.Diagnostics;
using System.Runtime.ExceptionServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Protocol.Framing;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Shared bounded passive listen-only CAN acquisition workflow over a caller-owned duplex stream.
/// Coordinates armed read readiness, single Start/Stop control emission, single-owner transport close,
/// bounded cleanup deadlines, and separation of provisional wire frames from confirmed SQLite commits.
/// </summary>
public static class PassiveCanCaptureWorkflow
{
    /// <param name="onSessionLockStillHeld">
    /// Called before this method ends when the recorder still owns its session lock, because it did not stop within its
    /// deadline. The passed task completes when the lock is released.
    /// </param>
    public static async Task<PassiveCanCaptureResult> RunAsync(
        Stream transport,
        ISessionStore store,
        string sessionId,
        int bitrateBps,
        byte busId,
        Action closeTransport,
        CancellationToken captureStopToken,
        CancellationToken hardAbortToken,
        TimeSpan? cleanupDeadline = null,
        Action<PassiveCanCaptureSnapshot>? onSnapshot = null,
        Action<RawObservationEvent>? onProvisionalObservation = null,
        RecordingOptions? recordingOptions = null,
        long generationId = 0,
        string? scenarioId = null,
        Action<Task>? onSessionLockStillHeld = null,
        Action<ClockSegment>? onClockSegment = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(closeTransport);
        if (cleanupDeadline.HasValue && cleanupDeadline.Value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupDeadline), "Cleanup deadline must be positive.");
        }

        if (!transport.CanRead || !transport.CanWrite)
        {
            throw new ArgumentException("The acquisition transport must support both reads and writes.", nameof(transport));
        }

        byte[] startCommand = PassiveCanControlRequest.CreateStartPassiveCan(bitrateBps, busId);
        byte[] stopCommand = PassiveCanControlRequest.CreateStopCapture();
        RecordingOptions effectiveRecordingOptions = recordingOptions ?? RecordingOptions.Default;
        effectiveRecordingOptions.Validate();
        TimeSpan effectiveCleanupDeadline = cleanupDeadline ?? effectiveRecordingOptions.CleanupDeadline;

        var transportCloser = new SingleOwnerTransportCloser(closeTransport);
        var stateTracker = new SnapshotTracker(generationId, sessionId, onSnapshot);
        stateTracker.Transition(PassiveCanCaptureState.Starting);

        var firstReadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signaledTransport = new ReadSignalingStream(transport, firstReadStarted);
        var wireSource = new WireObservationSource(signaledTransport, new WireSessionOptions
        {
            LeaveStreamOpen = true,
            CompletionPolicy = WireCaptureCompletionPolicy.TerminalMessage,
            AcquisitionMethod = AcquisitionMethod.LiveAdapter,
            MaxProtocolMinor = WireConstants.ProtocolMinorV11,
            ExpectedOrigin = EvidenceOrigin.Physical,
            ExpectedBusId = busId,
            StrictPassiveCanProfile = true,
            ProvenanceVerification = ProvenanceVerification.Unverified,
            SourceId = "ovl.adapter.wire.usb-can-passive",
            SourceVersion = "1.1.0",
            GeneratorId = "ovl.firmware.esp32s3-passive-can",
            GeneratorVersion = "1.1",
            ScenarioId = scenarioId ?? $"passive-can-bus{busId}-{bitrateBps}bps",
            ScenarioVersion = "1.1",
            ReadBufferBytes = 4096,
        });

        var observedSource = new ObservingSource(
            wireSource,
            onObservation: ev =>
            {
                stateTracker.RecordProvisionalObservation(signaledTransport.BytesRead);
                onProvisionalObservation?.Invoke(ev);
            },
            onClockSegment,
            onReadCompleted: () => stateTracker.TransitionIfActive(PassiveCanCaptureState.Draining, signaledTransport.BytesRead));

        var observedStore = new ObservingSessionStore(
            store,
            onCommit: (receipt, obsCount, qualCount) =>
                stateTracker.RecordSqlCommit(receipt.LastCommittedAppendIndex, obsCount, qualCount, signaledTransport.BytesRead));

        using var writeLock = new SemaphoreSlim(1, 1);
        using var operationCts = CancellationTokenSource.CreateLinkedTokenSource(hardAbortToken);
        Task<RecordingResult>? recording = null;
        PassiveCanCaptureResult? result = null;
        Exception? primaryException = null;
        var cleanupErrors = new List<Exception>();
        Task stopSenderTask = Task.CompletedTask;
        CancellationTokenRegistration stopReg = default;
        int stopSent = 0;
        var triggerClock = new Stopwatch();

        try
        {
            recording = RecordingCoordinator.RecordAsync(
                observedSource,
                observedStore,
                effectiveRecordingOptions,
                sessionId,
                operationCts.Token);

            using var preStartCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token, captureStopToken);
            Task ready = await Task.WhenAny(firstReadStarted.Task, recording).WaitAsync(preStartCts.Token).ConfigureAwait(false);
            if (ready == recording)
            {
                RecordingResult earlyResult = await recording.ConfigureAwait(false);
                PassiveCanCaptureState terminal = DetermineTerminalState(earlyResult, wireSource.BenchVerdict);
                stateTracker.CompleteTerminal(terminal, earlyResult, wireSource.BenchVerdict, signaledTransport.BytesRead, TimeSpan.Zero);
                result = new PassiveCanCaptureResult(
                    earlyResult,
                    TriggerSent: false,
                    StopSent: false,
                    signaledTransport.BytesRead,
                    TimeSpan.Zero,
                    terminal,
                    wireSource.BenchVerdict);
            }
            else
            {
                await firstReadStarted.Task.ConfigureAwait(false);
                operationCts.Token.ThrowIfCancellationRequested();
                captureStopToken.ThrowIfCancellationRequested();

                if (recording.IsCompleted)
                {
                    RecordingResult earlyResult = await recording.ConfigureAwait(false);
                    PassiveCanCaptureState terminal = DetermineTerminalState(earlyResult, wireSource.BenchVerdict);
                    stateTracker.CompleteTerminal(terminal, earlyResult, wireSource.BenchVerdict, signaledTransport.BytesRead, TimeSpan.Zero);
                    result = new PassiveCanCaptureResult(
                        earlyResult,
                        TriggerSent: false,
                        StopSent: false,
                        signaledTransport.BytesRead,
                        TimeSpan.Zero,
                        terminal,
                        wireSource.BenchVerdict);
                }
                else
                {
                    triggerClock.Start();
                    await writeLock.WaitAsync(operationCts.Token).ConfigureAwait(false);
                    try
                    {
                        await transport.WriteAsync(startCommand, operationCts.Token).ConfigureAwait(false);
                        await transport.FlushAsync(operationCts.Token).ConfigureAwait(false);
                    }
                    finally
                    {
                        writeLock.Release();
                    }

                    stateTracker.MarkStartSent(signaledTransport.BytesRead);

                    stopReg = captureStopToken.Register(() =>
                    {
                        if (Interlocked.Exchange(ref stopSent, 1) != 0)
                        {
                            return;
                        }

                        stateTracker.MarkStopRequested(signaledTransport.BytesRead);

                        stopSenderTask = Task.Run(async () =>
                        {
                            try
                            {
                                using var stopWriteCts = CancellationTokenSource.CreateLinkedTokenSource(operationCts.Token);
                                stopWriteCts.CancelAfter(effectiveCleanupDeadline);
                                await writeLock.WaitAsync(stopWriteCts.Token).ConfigureAwait(false);
                                try
                                {
                                    await transport.WriteAsync(stopCommand, stopWriteCts.Token).ConfigureAwait(false);
                                    await transport.FlushAsync(stopWriteCts.Token).ConfigureAwait(false);
                                }
                                finally
                                {
                                    writeLock.Release();
                                }
                            }
                            catch (Exception ex) when (ex is not OutOfMemoryException)
                            {
                                // Wait below will abort cleanly if terminal frame never arrives.
                            }
                        });

                        try
                        {
                            operationCts.CancelAfter(effectiveCleanupDeadline);
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    });

                    RecordingResult recordingResult = await recording.WaitAsync(operationCts.Token).ConfigureAwait(false);
                    triggerClock.Stop();
                    PassiveCanCaptureState terminal = DetermineTerminalState(recordingResult, wireSource.BenchVerdict);
                    stateTracker.CompleteTerminal(
                        terminal,
                        recordingResult,
                        wireSource.BenchVerdict,
                        signaledTransport.BytesRead,
                        triggerClock.Elapsed);
                    result = new PassiveCanCaptureResult(
                        recordingResult,
                        TriggerSent: true,
                        StopSent: Volatile.Read(ref stopSent) != 0,
                        signaledTransport.BytesRead,
                        triggerClock.Elapsed,
                        terminal,
                        wireSource.BenchVerdict);
                }
            }
        }
        catch (Exception ex)
        {
            primaryException = ex;
        }
        finally
        {
            await stopReg.DisposeAsync().ConfigureAwait(false);

            if (primaryException is not null)
            {
                try
                {
                    operationCts.Cancel();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    cleanupErrors.Add(new InvalidOperationException("Cancelling the passive CAN acquisition failed.", ex));
                }

                try
                {
                    transportCloser.Close();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    cleanupErrors.Add(new InvalidOperationException("Closing the acquisition transport failed.", ex));
                }
            }

            try
            {
                await stopSenderTask.WaitAsync(effectiveCleanupDeadline).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Non-fatal if hard abort already cancelled write.
            }

            RecordingResult? drainedRecording = null;
            if (recording is not null)
            {
                if (!recording.IsCompleted)
                {
                    try
                    {
                        drainedRecording = await recording.WaitAsync(effectiveCleanupDeadline).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (recording.IsCanceled)
                    {
                        // The recorder stopped because we cancelled it. That is a completed drain, not a cleanup failure.
                    }
                    catch (TimeoutException ex) when (!recording.IsCompleted)
                    {
                        cleanupErrors.Add(new InvalidOperationException(
                            $"The recorder did not finish within the {effectiveCleanupDeadline.TotalSeconds:F1}s cleanup deadline and still owns its session lock.",
                            ex));
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        cleanupErrors.Add(new InvalidOperationException("Waiting for the recorder to drain failed.", ex));
                    }
                }
                else if (recording.IsCompletedSuccessfully)
                {
                    drainedRecording = recording.Result;
                }

                Task lockRelease = ObserveLockReleaseAsync(recording);
                if (!lockRelease.IsCompleted)
                {
                    onSessionLockStillHeld?.Invoke(lockRelease);
                }
            }

            try
            {
                await wireSource.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                cleanupErrors.Add(new InvalidOperationException("Disposing the wire observation source failed.", ex));
            }

            if (primaryException is not null)
            {
                PassiveCanCaptureState terminal = drainedRecording is not null
                    ? DetermineTerminalState(drainedRecording, wireSource.BenchVerdict)
                    : (stateTracker.CommittedObservationCount > 0 ? PassiveCanCaptureState.Incomplete : PassiveCanCaptureState.Faulted);
                stateTracker.CompleteFailure(
                    terminal,
                    drainedRecording,
                    wireSource.BenchVerdict,
                    signaledTransport.BytesRead,
                    triggerClock.Elapsed,
                    primaryException.Message);
            }
        }

        if (primaryException is not null)
        {
            if (cleanupErrors.Count > 0)
            {
                throw new AggregateException(
                    "Passive CAN acquisition failed and one or more cleanup operations also failed.",
                    [primaryException, .. cleanupErrors]);
            }

            ExceptionDispatchInfo.Capture(primaryException).Throw();
        }

        if (cleanupErrors.Count > 0)
        {
            throw new AggregateException(
                "Passive CAN acquisition completed, but cleanup failed.",
                cleanupErrors);
        }

        return result!;
    }

    /// <summary>Completes when the recorder has let go of its session lock, however it ended; also observes a late fault.</summary>
    private static async Task ObserveLockReleaseAsync(Task recording)
    {
        try
        {
            await recording.ConfigureAwait(false);
        }
        catch (SessionLockStillHeldException ex)
        {
            await ex.Released.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Any other end of the recorder comes after its writer released the lock, or before it was taken.
        }
    }

    internal static PassiveCanCaptureState DetermineTerminalState(
        RecordingResult recording,
        PassiveBenchVerdict? verdict)
    {
        if (recording.FinalizationConfirmed
            && recording.Completeness == CompletenessStatus.Complete
            && recording.OperationalOutcome == OperationalOutcome.StoppedNormally
            && !recording.HasUnknownLoss
            && !recording.HasAmbiguousCommit
            && (verdict is null || verdict.Passed))
        {
            return PassiveCanCaptureState.Complete;
        }

        if (recording.Completeness == CompletenessStatus.Incomplete
            && (recording.CommittedObservationCount > 0 || recording.CommittedCursor > 0))
        {
            return PassiveCanCaptureState.Incomplete;
        }

        return PassiveCanCaptureState.Faulted;
    }

    private sealed class SnapshotTracker(
        long generationId,
        string sessionId,
        Action<PassiveCanCaptureSnapshot>? onSnapshot)
    {
        private readonly Lock _gate = new();
        private PassiveCanCaptureState _state = PassiveCanCaptureState.Idle;
        private bool _startSent;
        private bool _stopSent;
        private long _bytesRead;
        private long _committedCursor;
        private int _committedObservations;
        private int _committedQualityEvents;
        private int _provisionalFrames;

        public int CommittedObservationCount
        {
            get
            {
                lock (_gate)
                {
                    return _committedObservations;
                }
            }
        }

        public void Transition(PassiveCanCaptureState state)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                if (IsTerminal(_state))
                {
                    return;
                }

                _state = state;
                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void MarkStartSent(long bytesRead)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                _startSent = true;
                _bytesRead = bytesRead;
                if (_state is PassiveCanCaptureState.Idle or PassiveCanCaptureState.Starting)
                {
                    _state = PassiveCanCaptureState.Capturing;
                }

                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void MarkStopRequested(long bytesRead)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                _stopSent = true;
                _bytesRead = bytesRead;
                if (_state is PassiveCanCaptureState.Starting or PassiveCanCaptureState.Capturing)
                {
                    _state = PassiveCanCaptureState.Quiescing;
                }

                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void TransitionIfActive(PassiveCanCaptureState nextState, long bytesRead)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                _bytesRead = bytesRead;
                if (IsTerminal(_state) || _state >= nextState)
                {
                    return;
                }

                _state = nextState;
                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void RecordProvisionalObservation(long bytesRead)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                _bytesRead = bytesRead;
                _provisionalFrames++;
                if (_state is PassiveCanCaptureState.Idle or PassiveCanCaptureState.Starting)
                {
                    _state = PassiveCanCaptureState.Capturing;
                }

                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void RecordSqlCommit(long cursor, int obsCount, int qualCount, long bytesRead)
        {
            PassiveCanCaptureSnapshot? snapshot;
            lock (_gate)
            {
                _bytesRead = bytesRead;
                if (cursor > _committedCursor)
                {
                    _committedCursor = cursor;
                }

                _committedObservations = obsCount;
                _committedQualityEvents = qualCount;
                snapshot = BuildSnapshotLocked(TimeSpan.Zero, null, null, null);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void CompleteTerminal(
            PassiveCanCaptureState terminalState,
            RecordingResult recording,
            PassiveBenchVerdict verdict,
            long bytesRead,
            TimeSpan duration)
        {
            PassiveCanCaptureSnapshot snapshot;
            lock (_gate)
            {
                _state = terminalState;
                _bytesRead = bytesRead;
                _committedCursor = Math.Max(_committedCursor, recording.CommittedCursor);
                _committedObservations = Math.Max(_committedObservations, recording.CommittedObservationCount);
                _committedQualityEvents = Math.Max(_committedQualityEvents, recording.CommittedQualityEventCount);
                snapshot = BuildSnapshotLocked(duration, recording, verdict, recording.FailureDetail);
            }

            onSnapshot?.Invoke(snapshot);
        }

        public void CompleteFailure(
            PassiveCanCaptureState terminalState,
            RecordingResult? recording,
            PassiveBenchVerdict verdict,
            long bytesRead,
            TimeSpan duration,
            string failureDetail)
        {
            PassiveCanCaptureSnapshot snapshot;
            lock (_gate)
            {
                if (IsTerminal(_state))
                {
                    return;
                }

                _state = terminalState;
                _bytesRead = bytesRead;
                if (recording is not null)
                {
                    _committedCursor = Math.Max(_committedCursor, recording.CommittedCursor);
                    _committedObservations = Math.Max(_committedObservations, recording.CommittedObservationCount);
                    _committedQualityEvents = Math.Max(_committedQualityEvents, recording.CommittedQualityEventCount);
                }

                snapshot = BuildSnapshotLocked(duration, recording, verdict, recording?.FailureDetail ?? failureDetail);
            }

            onSnapshot?.Invoke(snapshot);
        }

        private PassiveCanCaptureSnapshot BuildSnapshotLocked(
            TimeSpan duration,
            RecordingResult? recording,
            PassiveBenchVerdict? verdict,
            string? failureDetail) =>
            new(
                _state,
                generationId,
                sessionId,
                _startSent,
                _stopSent,
                _bytesRead,
                _committedCursor,
                _committedObservations,
                _committedQualityEvents,
                _provisionalFrames,
                recording?.KnownLostCount ?? 0,
                recording?.HasUnknownLoss ?? false,
                recording is not null && (recording.HasUnknownLoss || recording.HasAmbiguousCommit || recording.CompletenessReasons.Contains("UnknownTail")),
                recording?.Completeness,
                recording?.OperationalOutcome,
                recording?.FinalRuntimeState,
                recording?.FinalizationConfirmed ?? false,
                duration,
                failureDetail,
                verdict);

        private static bool IsTerminal(PassiveCanCaptureState state) =>
            state is PassiveCanCaptureState.Complete or PassiveCanCaptureState.Incomplete or PassiveCanCaptureState.Faulted;
    }

    private sealed class ObservingSource(
        WireObservationSource inner,
        Action<RawObservationEvent> onObservation,
        Action<ClockSegment>? onClockSegment,
        Action onReadCompleted) : IObservationSource
    {
        public SourceDescriptor Descriptor => inner.Descriptor;

        public async IAsyncEnumerable<SourceEvent> ReadAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            try
            {
                await foreach (SourceEvent ev in inner.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    if (ev is RawObservationEvent obs)
                    {
                        onObservation(obs);
                    }
                    else if (ev is ClockSegmentAnnouncement clock)
                    {
                        onClockSegment?.Invoke(clock.Segment);
                    }

                    yield return ev;
                }
            }
            finally
            {
                onReadCompleted();
            }
        }

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class ObservingSessionStore(
        ISessionStore inner,
        Action<CommitReceipt, int, int> onCommit) : ISessionStore
    {
        public async ValueTask<ISessionWriter> CreateSessionAsync(
            SessionInitRequest request,
            CancellationToken cancellationToken)
        {
            ISessionWriter writer = await inner.CreateSessionAsync(request, cancellationToken).ConfigureAwait(false);
            return new ObservingSessionWriter(writer, onCommit);
        }
    }

    private sealed class ObservingSessionWriter(
        ISessionWriter inner,
        Action<CommitReceipt, int, int> onCommit) : ISessionWriter
    {
        private int _observations;
        private int _qualityEvents;

        public string SessionId => inner.SessionId;
        public long CommittedCursor => inner.CommittedCursor;

        public ValueTask MarkRecordingAsync(CancellationToken cancellationToken) =>
            inner.MarkRecordingAsync(cancellationToken);

        public async ValueTask<CommitReceipt> AppendBatchAsync(EvidenceBatch batch, CancellationToken cancellationToken)
        {
            CommitReceipt receipt = await inner.AppendBatchAsync(batch, cancellationToken).ConfigureAwait(false);
            if (batch.Records.Count > 0)
            {
                int batchObs = 0;
                int batchQual = 0;
                foreach (AssembledRecord record in batch.Records)
                {
                    if (record.Kind == RecordKind.QualityEvent)
                    {
                        batchQual++;
                    }
                    else
                    {
                        batchObs++;
                    }
                }

                int totalObs = Interlocked.Add(ref _observations, batchObs);
                int totalQual = Interlocked.Add(ref _qualityEvents, batchQual);
                onCommit(receipt, totalObs, totalQual);
            }

            return receipt;
        }

        public ValueTask FinalizeAsync(SessionFinalization finalization, CancellationToken cancellationToken) =>
            inner.FinalizeAsync(finalization, cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
