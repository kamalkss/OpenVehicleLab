using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Window-owned, race-free lifecycle controller for diagnostic adapter connection,
/// background recording orchestration, tab attach/detach view separation, generation-guarded
/// UI updates, idempotent stopping, and bounded non-blocking shutdown.
/// </summary>
public sealed class AcquisitionLifecycleController : IAsyncDisposable
{
    public static readonly TimeSpan DefaultShutdownTimeout = TimeSpan.FromSeconds(12);
    public const int MaxBufferedObservationsPerOperation = 120;
    public const int MaxCapturedDtcLabels = 256;

    private readonly IAcquisitionSessionRunner _runner;
    private readonly object _gate = new();
    private readonly Dictionary<string, Queue<ElmAcquisitionObservation>> _recentObservationsByOp = new(StringComparer.Ordinal);
    private readonly List<string> _capturedDtcLabels = [];

    private AcquisitionLifecycleState _state = AcquisitionLifecycleState.Idle;
    private long _generation;
    private CancellationTokenSource? _activeOperationCts;
    private Task? _activeWorkerTask;
    private Task? _lastRecordingWorkerTask;
    private Task? _inFlightDisconnectTask;
    private Task<RecordingResult?>? _inFlightStopTask;
    private Task<AcquisitionShutdownOutcome>? _shutdownTask;
    private string? _activeSessionId;
    private string? _activeWorkspaceRoot;
    private RecordingResult? _lastResult;
    private string? _lastError;
    private bool _isUiAttached;
    private long _observationCount;
    private DateTimeOffset? _lastObservationUtc;

    private ElmAcquisitionState _cachedAdapterState = ElmAcquisitionState.Disconnected;
    private bool _cachedIsConnected;
    private string _cachedAdapterIdentity = "(disconnected)";
    private string _cachedProtocolDescription = "Unknown";
    private ImmutableHashSet<byte> _cachedSupportedPids = [];
    private ImmutableArray<ElmAcquisitionObservation> _cachedDiscoveryObservations = [];

    public AcquisitionLifecycleController(IAcquisitionSessionRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        RefreshCachedAdapterMetadataLocked();
    }

    public event Action<AcquisitionLifecycleSnapshot>? SnapshotChanged;

    public event Action<ElmAcquisitionObservation>? ObservationReceived;

    public AcquisitionLifecycleState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public long Generation
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    public bool IsUiAttached
    {
        get
        {
            lock (_gate)
            {
                return _isUiAttached;
            }
        }
    }

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _state is AcquisitionLifecycleState.Starting
                    or AcquisitionLifecycleState.Recording
                    or AcquisitionLifecycleState.Stopping
                    or AcquisitionLifecycleState.Draining
                    or AcquisitionLifecycleState.Finalizing;
            }
        }
    }

    internal int? OneTimeReadsLeft => _runner.OneTimeReadsLeft;

    internal (double Volts, int Number)? BatteryReading => _runner.BatteryReading;

    internal IReadOnlyList<string> LinkNotes => _runner.LinkNotes;

    internal Task? LastRecordingWorkerTask
    {
        get
        {
            lock (_gate)
            {
                return _lastRecordingWorkerTask;
            }
        }
    }

    public AcquisitionLifecycleSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            if (_state != AcquisitionLifecycleState.Disposed)
            {
                RefreshCachedAdapterMetadataLocked();
            }

            return BuildSnapshotLocked();
        }
    }

    public AcquisitionLifecycleSnapshot AttachUi()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == AcquisitionLifecycleState.Disposed, this);
            _isUiAttached = true;
            RefreshCachedAdapterMetadataLocked();
            return BuildSnapshotLocked();
        }
    }

    public void DetachUi()
    {
        lock (_gate)
        {
            if (_state == AcquisitionLifecycleState.Disposed)
            {
                return;
            }

            _isUiAttached = false;
        }
    }

    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        long generation;
        CancellationTokenSource opCts;
        Task worker;
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == AcquisitionLifecycleState.Disposed, this);
            if (_state is not (AcquisitionLifecycleState.Idle or AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted)
                || (_inFlightDisconnectTask is { IsCompleted: false }))
            {
                throw new InvalidOperationException($"Cannot connect while acquisition lifecycle state is '{_state}' or disconnecting.");
            }

            if (_runner.IsConnected)
            {
                throw new InvalidOperationException("Acquisition adapter is already connected.");
            }

            generation = ++_generation;
            opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeOperationCts = opCts;
            _lastError = null;
            _state = AcquisitionLifecycleState.Connecting;
            _cachedAdapterState = ElmAcquisitionState.Connecting;

            if (_isUiAttached)
            {
                snapshotToEmit = BuildSnapshotLocked();
            }

            worker = Task.Run(() => RunConnectWorkerAsync(generation, opCts), CancellationToken.None);
            _activeWorkerTask = worker;
        }

        EmitSnapshotIfPresent(snapshotToEmit);
        await worker.ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;
        Task? disconnectTask = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == AcquisitionLifecycleState.Disposed, this);
            if (_state is not (AcquisitionLifecycleState.Idle or AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted)
                || (_inFlightDisconnectTask is { IsCompleted: false }))
            {
                throw new InvalidOperationException($"Cannot disconnect while acquisition lifecycle state is '{_state}' or already disconnecting.");
            }

            if (!_runner.IsConnected)
            {
                _cachedAdapterState = ElmAcquisitionState.Disconnected;
                _cachedIsConnected = false;
                _cachedAdapterIdentity = "(disconnected)";
                _cachedProtocolDescription = "Disconnected";
                _cachedSupportedPids = [];
                _cachedDiscoveryObservations = [];
                _state = AcquisitionLifecycleState.Idle;
                _lastError = null;
                if (_isUiAttached)
                {
                    snapshotToEmit = BuildSnapshotLocked();
                }

                goto EmitAndReturn;
            }

            disconnectTask = ExecuteDisconnectInternalAsync(cancellationToken);
            _inFlightDisconnectTask = disconnectTask;
        }

        await disconnectTask.ConfigureAwait(false);
        return;

    EmitAndReturn:
        EmitSnapshotIfPresent(snapshotToEmit);
    }

    private async Task ExecuteDisconnectInternalAsync(CancellationToken cancellationToken)
    {
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;
        try
        {
            await _runner.DisconnectAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                if (_state == AcquisitionLifecycleState.Disposed)
                {
                    return;
                }

                RefreshCachedAdapterMetadataLocked();
                _state = AcquisitionLifecycleState.Idle;
                _lastError = null;
                if (_isUiAttached)
                {
                    snapshotToEmit = BuildSnapshotLocked();
                }
            }
        }
        finally
        {
            lock (_gate)
            {
                _inFlightDisconnectTask = null;
            }
        }

        EmitSnapshotIfPresent(snapshotToEmit);
    }

    public async Task StartRecordingAsync(
        IReadOnlyList<ElmApprovedOperation> polledOperations,
        string workspaceRoot,
        string sessionId,
        TimeSpan pollInterval,
        int maxCycles,
        RecordingOptions? recordingOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(polledOperations);
        if (polledOperations.Count == 0)
        {
            throw new ArgumentException("At least one approved operation is required to start recording.", nameof(polledOperations));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentOutOfRangeException.ThrowIfLessThan(pollInterval, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxCycles, 0);

        RecordingOptions effectiveOptions = recordingOptions ?? RecordingOptions.Default;
        effectiveOptions.Validate();

        long generation;
        CancellationTokenSource opCts;
        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == AcquisitionLifecycleState.Disposed, this);
            if (_state is not (AcquisitionLifecycleState.Idle or AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted))
            {
                throw new InvalidOperationException($"Cannot start recording while acquisition lifecycle state is '{_state}'.");
            }

            if (!_runner.IsConnected)
            {
                throw new InvalidOperationException("Acquisition adapter must be connected before starting recording.");
            }

            generation = ++_generation;
            opCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _activeOperationCts = opCts;
            _inFlightStopTask = null;
            _activeSessionId = sessionId;
            _activeWorkspaceRoot = workspaceRoot;
            _lastResult = null;
            _lastError = null;
            _observationCount = 0;
            _lastObservationUtc = null;
            _recentObservationsByOp.Clear();
            _capturedDtcLabels.Clear();
            _state = AcquisitionLifecycleState.Starting;

            if (_isUiAttached)
            {
                snapshotToEmit = BuildSnapshotLocked();
            }

            _activeWorkerTask = Task.Run(
                () => RunRecordingWorkerAsync(
                    generation,
                    polledOperations,
                    workspaceRoot,
                    sessionId,
                    pollInterval,
                    maxCycles,
                    effectiveOptions,
                    opCts,
                    startedTcs),
                CancellationToken.None);
            _lastRecordingWorkerTask = _activeWorkerTask;
        }

        EmitSnapshotIfPresent(snapshotToEmit);
        await startedTcs.Task.ConfigureAwait(false);
    }

    /// <summary>Marks this moment of the recording that is running. False when none is.</summary>
    public bool MarkEvent(EventBookmarkKind kind, string? note = null)
    {
        lock (_gate)
        {
            return _state == AcquisitionLifecycleState.Recording && _runner.MarkEvent(kind, note);
        }
    }

    public Task<RecordingResult?> StopRecordingAsync()
    {
        CancellationTokenSource? ctsToCancel;
        Task? workerToAwait;
        Task<RecordingResult?> stopTask;
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_state == AcquisitionLifecycleState.Disposed, this);

            if (_inFlightStopTask is not null)
            {
                return _inFlightStopTask;
            }

            if (_state is AcquisitionLifecycleState.Idle or AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted)
            {
                return Task.FromResult(_lastResult);
            }

            if (_state == AcquisitionLifecycleState.Connecting)
            {
                throw new InvalidOperationException("Cannot stop recording while adapter connection is in progress.");
            }

            if (_state is AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording)
            {
                _state = AcquisitionLifecycleState.Stopping;
                if (_isUiAttached)
                {
                    snapshotToEmit = BuildSnapshotLocked();
                }
            }

            ctsToCancel = _activeOperationCts;
            workerToAwait = _activeWorkerTask;
            long stopGeneration = _generation;
            stopTask = WaitForStopCompletionAsync(stopGeneration, ctsToCancel, workerToAwait);
            _inFlightStopTask = stopTask;
        }

        EmitSnapshotIfPresent(snapshotToEmit);
        return stopTask;
    }

    public Task<AcquisitionShutdownOutcome> ShutdownAsync(
        TimeSpan shutdownTimeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(shutdownTimeout, TimeSpan.Zero);

        lock (_gate)
        {
            if (_shutdownTask is not null)
            {
                return _shutdownTask;
            }

            AcquisitionLifecycleState startState = _state;
            CancellationTokenSource? activeCts = _activeOperationCts;
            Task? activeWorker = _activeWorkerTask ?? _inFlightDisconnectTask;
            string? sessionId = _activeSessionId;

            if (_state is AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording)
            {
                _state = AcquisitionLifecycleState.Stopping;
            }

            // Detach UI immediately so teardown never emits stale callbacks into a closing view.
            _isUiAttached = false;

            _shutdownTask = ExecuteShutdownAsync(
                startState,
                activeCts,
                activeWorker,
                sessionId,
                shutdownTimeout,
                cancellationToken);
            return _shutdownTask;
        }
    }

    public async ValueTask DisposeAsync()
    {
        _ = await ShutdownAsync(DefaultShutdownTimeout).ConfigureAwait(false);
    }

    private async Task RunConnectWorkerAsync(long generation, CancellationTokenSource opCts)
    {
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;
        try
        {
            await _runner.ConnectAsync(opCts.Token).ConfigureAwait(false);

            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    RefreshCachedAdapterMetadataLocked();
                    _lastError = null;
                    _state = AcquisitionLifecycleState.Idle;
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    RefreshCachedAdapterMetadataLocked();
                    _lastError = "Adapter connection cancelled.";
                    _state = AcquisitionLifecycleState.Idle;
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }

            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    RefreshCachedAdapterMetadataLocked();
                    _lastError = ex.Message;
                    _state = AcquisitionLifecycleState.Faulted;
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }

            throw;
        }
        finally
        {
            EmitSnapshotIfPresent(snapshotToEmit);
            lock (_gate)
            {
                if (ReferenceEquals(_activeOperationCts, opCts))
                {
                    _activeOperationCts = null;
                    _activeWorkerTask = null;
                }
            }

            opCts.Dispose();
        }
    }

    private async Task RunRecordingWorkerAsync(
        long generation,
        IReadOnlyList<ElmApprovedOperation> polledOperations,
        string workspaceRoot,
        string sessionId,
        TimeSpan pollInterval,
        int maxCycles,
        RecordingOptions effectiveOptions,
        CancellationTokenSource opCts,
        TaskCompletionSource startedTcs)
    {
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;
        try
        {
            RecordingResult result = await _runner.RunRecordingAsync(
                polledOperations,
                workspaceRoot,
                sessionId,
                pollInterval,
                maxCycles,
                effectiveOptions,
                phase => HandleRunnerPhaseChanged(generation, phase, startedTcs),
                obs => HandleRunnerObservation(generation, obs),
                opCts.Token).ConfigureAwait(false);

            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    _lastResult = result;
                    bool isFault = !result.FinalizationConfirmed
                        || result.FinalRuntimeState == RuntimeSessionState.Faulted
                        || result.OperationalOutcome == OperationalOutcome.Faulted;
                    _lastError = isFault
                        ? (result.FailureDetail
                            ?? $"Recording ended with state '{result.FinalRuntimeState}', outcome '{result.OperationalOutcome}', FinalizationConfirmed={result.FinalizationConfirmed}.")
                        : null;
                    _state = isFault ? AcquisitionLifecycleState.Faulted : AcquisitionLifecycleState.Completed;
                    RefreshCachedAdapterMetadataLocked();
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }

            startedTcs.TrySetResult();
        }
        catch (OperationCanceledException oce)
        {
            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    bool expectedCancel = opCts.IsCancellationRequested;
                    _lastError = expectedCancel ? null : oce.Message;
                    _state = expectedCancel ? AcquisitionLifecycleState.Completed : AcquisitionLifecycleState.Faulted;
                    RefreshCachedAdapterMetadataLocked();
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }

            CancellationToken token = oce.CancellationToken.CanBeCanceled ? oce.CancellationToken : opCts.Token;
            if (token.IsCancellationRequested)
            {
                startedTcs.TrySetCanceled(token);
            }
            else
            {
                startedTcs.TrySetException(oce);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_gate)
            {
                if (_state != AcquisitionLifecycleState.Disposed && generation == _generation)
                {
                    _lastError = ex.Message;
                    _state = AcquisitionLifecycleState.Faulted;
                    RefreshCachedAdapterMetadataLocked();
                    if (_isUiAttached)
                    {
                        snapshotToEmit = BuildSnapshotLocked();
                    }
                }
            }

            startedTcs.TrySetException(ex);
        }
        finally
        {
            EmitSnapshotIfPresent(snapshotToEmit);
            lock (_gate)
            {
                if (ReferenceEquals(_activeOperationCts, opCts))
                {
                    _activeOperationCts = null;
                    _activeWorkerTask = null;
                }
            }

            opCts.Dispose();
        }
    }

    private void HandleRunnerPhaseChanged(
        long generation,
        AcquisitionLifecycleState phase,
        TaskCompletionSource startedTcs)
    {
        AcquisitionLifecycleSnapshot? snapshotToEmit = null;
        bool resolveStarted = false;

        lock (_gate)
        {
            if (_state == AcquisitionLifecycleState.Disposed || generation != _generation)
            {
                return;
            }

            if (_state is not (AcquisitionLifecycleState.Starting
                or AcquisitionLifecycleState.Recording
                or AcquisitionLifecycleState.Stopping
                or AcquisitionLifecycleState.Draining
                or AcquisitionLifecycleState.Finalizing))
            {
                return;
            }

            AcquisitionLifecycleState previous = _state;
            switch (phase)
            {
                case AcquisitionLifecycleState.Starting:
                    break;
                case AcquisitionLifecycleState.Recording:
                    if (_state == AcquisitionLifecycleState.Starting)
                    {
                        _state = AcquisitionLifecycleState.Recording;
                        resolveStarted = true;
                    }

                    break;
                case AcquisitionLifecycleState.Draining:
                    if (_state is AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording or AcquisitionLifecycleState.Stopping)
                    {
                        _state = AcquisitionLifecycleState.Draining;
                    }

                    break;
                case AcquisitionLifecycleState.Finalizing:
                    if (_state is AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording or AcquisitionLifecycleState.Stopping or AcquisitionLifecycleState.Draining)
                    {
                        _state = AcquisitionLifecycleState.Finalizing;
                    }

                    break;
            }

            if (_state != previous)
            {
                RefreshCachedAdapterMetadataLocked();
                if (_isUiAttached)
                {
                    snapshotToEmit = BuildSnapshotLocked();
                }
            }
        }

        EmitSnapshotIfPresent(snapshotToEmit);
        if (resolveStarted)
        {
            startedTcs.TrySetResult();
        }
    }

    private void HandleRunnerObservation(long generation, ElmAcquisitionObservation observation)
    {
        bool emitToUi;

        lock (_gate)
        {
            if (_state == AcquisitionLifecycleState.Disposed || generation != _generation)
            {
                return;
            }

            if (_state is not (AcquisitionLifecycleState.Starting
                or AcquisitionLifecycleState.Recording
                or AcquisitionLifecycleState.Stopping
                or AcquisitionLifecycleState.Draining))
            {
                return;
            }

            _observationCount++;
            _lastObservationUtc = observation.ObservedUtc;

            string opId = observation.Operation.OperationId;
            if (!_recentObservationsByOp.TryGetValue(opId, out Queue<ElmAcquisitionObservation>? queue))
            {
                queue = new Queue<ElmAcquisitionObservation>();
                _recentObservationsByOp[opId] = queue;
            }

            queue.Enqueue(observation);
            while (queue.Count > MaxBufferedObservationsPerOperation)
            {
                queue.Dequeue();
            }

            if (!observation.Dtcs.IsDefaultOrEmpty)
            {
                foreach (ParsedDiagnosticTroubleCode dtc in observation.Dtcs)
                {
                    if (_capturedDtcLabels.Count >= MaxCapturedDtcLabels)
                    {
                        break;
                    }

                    string label = $"{dtc.DisplayCode} ({dtc.StatusCategory}, ECU {dtc.ReportingEcu ?? "?"})";
                    if (!_capturedDtcLabels.Contains(label, StringComparer.Ordinal))
                    {
                        _capturedDtcLabels.Add(label);
                    }
                }
            }

            emitToUi = _isUiAttached;
        }

        if (emitToUi)
        {
            ObservationReceived?.Invoke(observation);
        }
    }

    private async Task<RecordingResult?> WaitForStopCompletionAsync(
        long generation,
        CancellationTokenSource? ctsToCancel,
        Task? workerToAwait)
    {
        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Worker already completed and disposed its CTS.
            }
        }

        if (workerToAwait is not null)
        {
            try
            {
                await workerToAwait.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Worker failure/cancellation is already reflected in controller state and LastError.
                _ = ex;
            }
        }

        lock (_gate)
        {
            if (_generation == generation)
            {
                _inFlightStopTask = null;
            }

            return _lastResult;
        }
    }

    private async Task<AcquisitionShutdownOutcome> ExecuteShutdownAsync(
        AcquisitionLifecycleState startState,
        CancellationTokenSource? activeCts,
        Task? activeWorker,
        string? sessionId,
        TimeSpan shutdownTimeout,
        CancellationToken cancellationToken)
    {
        if (activeCts is not null)
        {
            try
            {
                activeCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Worker already completed and disposed its CTS.
            }
        }

        bool workerFaulted = false;
        bool workerCancelled = false;
        string? workerFailureDetail = null;

        if (activeWorker is not null && !activeWorker.IsCompleted)
        {
            using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            budgetCts.CancelAfter(shutdownTimeout);

            Task finished = await Task.WhenAny(
                    activeWorker,
                    Task.Delay(Timeout.Infinite, budgetCts.Token))
                .ConfigureAwait(false);

            if (finished != activeWorker)
            {
                AttachDeferredCleanup(activeWorker);

                RecordingResult? partialResult;
                string? activeSession;
                lock (_gate)
                {
                    _state = AcquisitionLifecycleState.Disposed;
                    _activeWorkerTask = null;
                    _activeOperationCts = null;
                    _inFlightStopTask = null;
                    partialResult = _lastResult;
                    activeSession = _activeSessionId ?? sessionId;
                }

                string timeoutDetail = cancellationToken.IsCancellationRequested
                    ? "Shutdown wait was cancelled before active acquisition worker terminated."
                    : $"Acquisition worker exceeded shutdown timeout ({shutdownTimeout.TotalMilliseconds:0} ms).";

                return new AcquisitionShutdownOutcome(
                    startState,
                    AcquisitionLifecycleState.Disposed,
                    CompletedWithinBudget: false,
                    FinalizationConfirmed: false,
                    RequiresRecoveryInspection: true,
                    activeSession,
                    partialResult,
                    timeoutDetail);
            }
        }

        if (activeWorker is not null)
        {
            try
            {
                await activeWorker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                workerCancelled = true;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                workerFaulted = true;
                workerFailureDetail = ex.Message;
            }
        }

        try
        {
            await _runner.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            workerFaulted = true;
            workerFailureDetail ??= ex.Message;
        }

        RecordingResult? finalResult;
        string? lastError;
        string? effectiveSessionId;

        lock (_gate)
        {
            _state = AcquisitionLifecycleState.Disposed;
            _activeWorkerTask = null;
            _activeOperationCts = null;
            _inFlightStopTask = null;
            finalResult = _lastResult;
            lastError = _lastError;
            effectiveSessionId = _activeSessionId ?? sessionId;
        }

        bool finalizationConfirmed = finalResult?.FinalizationConfirmed ?? false;
        bool wasRecordingActive = startState is AcquisitionLifecycleState.Starting
            or AcquisitionLifecycleState.Recording
            or AcquisitionLifecycleState.Stopping
            or AcquisitionLifecycleState.Draining
            or AcquisitionLifecycleState.Finalizing;

        bool requiresRecovery = false;
        if (finalResult is not null)
        {
            requiresRecovery = !finalResult.FinalizationConfirmed;
        }
        else if (wasRecordingActive && workerFaulted && !workerCancelled)
        {
            requiresRecovery = true;
        }

        string? combinedFailure = workerFailureDetail ?? (finalizationConfirmed ? null : lastError);

        return new AcquisitionShutdownOutcome(
            startState,
            AcquisitionLifecycleState.Disposed,
            CompletedWithinBudget: true,
            FinalizationConfirmed: finalizationConfirmed,
            RequiresRecoveryInspection: requiresRecovery,
            effectiveSessionId,
            finalResult,
            combinedFailure);
    }

    private void AttachDeferredCleanup(Task activeWorker)
    {
        _ = activeWorker.ContinueWith(
                async t =>
                {
                    _ = t.Exception;
                    try
                    {
                        await _runner.DisposeAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        // Deferred cleanup after shutdown timeout; preserve non-throwing observation.
                        _ = ex;
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default)
            .Unwrap()
            .ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
    }

    private void RefreshCachedAdapterMetadataLocked()
    {
        _cachedAdapterState = _runner.AdapterState;
        _cachedIsConnected = _runner.IsConnected;
        _cachedAdapterIdentity = _runner.AdapterIdentity;
        _cachedProtocolDescription = _runner.ProtocolDescription;
        _cachedSupportedPids = _runner.DiscoveredSupportedPids;
        _cachedDiscoveryObservations = _runner.DiscoveryObservations;
    }

    private AcquisitionLifecycleSnapshot BuildSnapshotLocked()
    {
        var recentBuilder = ImmutableArray.CreateBuilder<ElmAcquisitionObservation>();
        foreach (Queue<ElmAcquisitionObservation> queue in _recentObservationsByOp.Values)
        {
            foreach (ElmAcquisitionObservation obs in queue)
            {
                recentBuilder.Add(obs);
            }
        }

        return new AcquisitionLifecycleSnapshot(
            _state,
            _cachedAdapterState,
            _generation,
            _cachedIsConnected,
            IsRecording: _state == AcquisitionLifecycleState.Recording,
            IsStopInProgress: _state is AcquisitionLifecycleState.Stopping or AcquisitionLifecycleState.Draining or AcquisitionLifecycleState.Finalizing,
            IsUiAttached: _isUiAttached,
            _cachedAdapterIdentity,
            _cachedProtocolDescription,
            _cachedSupportedPids,
            _cachedDiscoveryObservations,
            _activeSessionId,
            _activeWorkspaceRoot,
            _lastResult,
            _lastError,
            _observationCount,
            _lastObservationUtc,
            recentBuilder.ToImmutable(),
            [.. _capturedDtcLabels]);
    }

    private void EmitSnapshotIfPresent(AcquisitionLifecycleSnapshot? snapshot)
    {
        if (snapshot is not null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }
    }
}
