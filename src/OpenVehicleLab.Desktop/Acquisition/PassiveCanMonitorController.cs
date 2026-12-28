using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Immutable UI snapshot for the passive CAN monitor.
/// Visibly separates provisional wire observations from the confirmed SQLite commit cursor
/// and tags every snapshot with a monotonic <see cref="GenerationId"/>.
/// </summary>
public sealed record PassiveCanMonitorSnapshot(
    PassiveCanCaptureState State,
    long GenerationId,
    string? WorkspaceRoot,
    string? SessionId,
    bool PhysicalModeLocked,
    bool StartSent,
    bool StopSent,
    long HostDeliveredBytes,
    long ConfirmedCommitCursor,
    int ConfirmedObservationCount,
    int ConfirmedQualityEventCount,
    int ProvisionalFrameCount,
    int ProvisionalOverflowKeyCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    bool HasUnknownTail,
    CompletenessStatus? Completeness,
    OperationalOutcome? OperationalOutcome,
    bool FinalizationConfirmed,
    string? FailureDetail,
    ImmutableArray<CanFrameDisplayRow> ProvisionalRows,
    bool IsTransportQuarantined = false,
    string? FailureStage = null,
    bool IsSessionLockHeld = false)
{
    /// <summary>What to tell the person about a recorder that outlived its capture; empty otherwise.</summary>
    public string RecorderNote => IsSessionLockHeld
        ? "The recording is still being closed; do not move or delete it yet."
        : string.Empty;
}

public sealed record ClosedPolicyStartResult(
    bool Started,
    OpenDecision Decision,
    PassiveCanCaptureResult? CaptureResult,
    bool PortOpened = false,
    string? LeaseConflictReason = null);

/// <summary>
/// Bounded controller for offline/synthetic passive CAN capture in WPF.
/// Owns one capture session at a time, enforces hard shutdown deadlines,
/// coalesces provisional UI updates with monotonic generation IDs,
/// separates confirmed SQLite commit cursors from provisional frames,
/// and never opens or constructs any physical serial port.
/// </summary>
public sealed class PassiveCanMonitorController : IAsyncDisposable
{
    public const int MaxProvisionalKeys = 512;
    public const int MaxRecentProvisionalRows = 500;
    public static readonly TimeSpan DefaultUiCoalesceInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan DefaultShutdownDeadline = TimeSpan.FromSeconds(5);

    private readonly Func<string, ISessionStore> _storeFactory;
    private readonly TimeSpan _coalesceInterval;
    private readonly Action<Action, TimeSpan>? _scheduleFlush;
    private readonly Lock _gate = new();

    private long _generationId;
    private (string WorkspaceRoot, string SessionId)? _selectedSessionKey;
    private PassiveCanCaptureState _state = PassiveCanCaptureState.Idle;
    private bool _startSent;
    private bool _stopSent;
    private long _hostDeliveredBytes;
    private long _confirmedCommitCursor;
    private int _confirmedObservationCount;
    private int _confirmedQualityEventCount;
    private int _provisionalFrameCount;
    private int _provisionalOverflowKeyCount;
    private long _knownLostCount;
    private bool _hasUnknownLoss;
    private bool _hasUnknownTail;
    private CompletenessStatus? _completeness;
    private OperationalOutcome? _operationalOutcome;
    private bool _finalizationConfirmed;
    private string? _failureDetail;
    private string? _failureStage;
    private bool _isTransportQuarantined;
    private bool _openInProgress;
    private string? _quarantineReason;
    private ClosedPolicyEndpointDescriptor? _quarantinedEndpoint;
    private IEndpointLease? _quarantinedLease;
    private IEndpointLeaseRegistry? _quarantinedRegistry;
    private ActiveCaptureRun? _quarantinedRun;

    private readonly Dictionary<CanFrameKey, int> _provisionalKeyCounts = [];
    private readonly Queue<CanFrameDisplayRow> _provisionalRows = new();
    private readonly List<CanFrameDisplayRow> _pendingProvisionalBatch = [];
    private bool _flushScheduled;
    private long _lastFlushTimestamp;
    private readonly CanIdTable _liveIds = new(MaxProvisionalKeys);
    private long _liveTickFrequencyHz;
    private long _lastFrameTimestamp;

    private readonly List<Task> _heldSessionLocks = [];
    private ActiveCaptureRun? _activeRun;
    private bool _disposed;

    public PassiveCanMonitorController(
        Func<string, ISessionStore>? storeFactory = null,
        TimeSpan? coalesceInterval = null,
        Action<Action, TimeSpan>? scheduleFlush = null)
    {
        _storeFactory = storeFactory ?? (workspace => new SqliteSessionStore(workspace));
        _coalesceInterval = coalesceInterval ?? DefaultUiCoalesceInterval;
        if (_coalesceInterval < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(coalesceInterval), "Coalesce interval must be non-negative.");
        }

        _scheduleFlush = scheduleFlush;
    }

    /// <summary>Physical serial/CAN acquisition remains locked closed-by-default in ordinary builds.</summary>
    public static bool PhysicalModeLocked => true;

    public bool HasQuarantinedOwnership
    {
        get
        {
            lock (_gate)
            {
                return _isTransportQuarantined;
            }
        }
    }

    /// <summary>
    /// True while a recorder that outlived its deadline still owns its session lock, even though its capture has ended.
    /// </summary>
    public bool IsSessionLockHeld
    {
        get
        {
            lock (_gate)
            {
                return _heldSessionLocks.Count > 0;
            }
        }
    }

    /// <summary>
    /// Completes when every recorder that outlived its deadline has released its session lock.
    /// Has no deadline of its own; callers bound the wait.
    /// </summary>
    public Task WaitForSessionLockReleaseAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_heldSessionLocks);
        }
    }

    public string? QuarantineReason
    {
        get
        {
            lock (_gate)
            {
                return _quarantineReason;
            }
        }
    }

    public ClosedPolicyEndpointDescriptor? QuarantinedEndpoint
    {
        get
        {
            lock (_gate)
            {
                return _quarantinedEndpoint;
            }
        }
    }

    public event Action<PassiveCanMonitorSnapshot>? SnapshotChanged;

    public long GenerationId
    {
        get
        {
            lock (_gate)
            {
                return _generationId;
            }
        }
    }

    public PassiveCanCaptureState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public (string WorkspaceRoot, string SessionId)? SelectedSessionKey
    {
        get
        {
            lock (_gate)
            {
                return _selectedSessionKey;
            }
        }
    }

    public PassiveCanMonitorSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return BuildSnapshotLocked();
        }
    }

    /// <summary>
    /// One row per identifier of the frames received in this capture. Unlike the recent rows of a snapshot it has seen
    /// every frame. Built only when asked for, because a busy bus changes it thousands of times a second.
    /// </summary>
    public ImmutableArray<CanIdRow> ReadLiveIds()
    {
        lock (_gate)
        {
            _liveIds.HasGaps = _hasUnknownLoss || _knownLostCount > 0;
            return _liveIds.Rows(_lastFrameTimestamp == 0 || IsTerminal(_state) ? TimeSpan.Zero : Stopwatch.GetElapsedTime(_lastFrameTimestamp));
        }
    }

    /// <summary>
    /// Explicitly selects a `(workspaceRoot, sessionId)` pair. If a capture is running for another
    /// session, its generation is invalidated immediately, stop/abort is signaled, and the old transport
    /// is closed within <paramref name="shutdownDeadline"/> before returning.
    /// </summary>
    public async Task SelectSessionAsync(
        string? workspaceRoot,
        string? sessionId,
        TimeSpan? shutdownDeadline = null)
    {
        (string WorkspaceRoot, string SessionId)? nextKey =
            string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(sessionId)
                ? null
                : (workspaceRoot, sessionId);

        ActiveCaptureRun? previousRun = null;
        PassiveCanMonitorSnapshot? snapshot = null;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (SameKey(_selectedSessionKey, nextKey))
            {
                return;
            }

            _selectedSessionKey = nextKey;
            _generationId++;
            previousRun = _activeRun;
            _activeRun = null;
            ResetDisplayStateLocked(PassiveCanCaptureState.Idle);
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);

        if (previousRun is not null)
        {
            await ShutdownRunAsync(previousRun, shutdownDeadline ?? DefaultShutdownDeadline).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts one bounded passive CAN capture using an injected synthetic duplex stream.
    /// Physical ports are never opened; only the caller-provided stream is used.
    /// </summary>
    public async Task<PassiveCanCaptureResult?> StartSyntheticCaptureAsync(
        string workspaceRoot,
        string sessionId,
        Func<(Stream Transport, Action CloseTransport)> duplexStreamFactory,
        int bitrateBps = 500_000,
        byte busId = 1,
        TimeSpan? cleanupDeadline = null,
        TimeSpan? hardShutdownDeadline = null,
        RecordingOptions? recordingOptions = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(duplexStreamFactory);

        TimeSpan effectiveCleanupDeadline = cleanupDeadline ?? DefaultShutdownDeadline;
        TimeSpan effectiveHardDeadline = hardShutdownDeadline ?? effectiveCleanupDeadline;

        ActiveCaptureRun? previousRun = null;
        ActiveCaptureRun currentRun;
        long runGeneration;
        PassiveCanMonitorSnapshot initialSnapshot;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isTransportQuarantined || _openInProgress)
            {
                return null;
            }
        }

        (Stream transport, Action closeTransport) = duplexStreamFactory();
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(closeTransport);

        var transportCloser = new SingleOwnerTransportCloser(closeTransport);
        var stopCts = new CancellationTokenSource();
        var abortCts = new CancellationTokenSource();
        var runTaskTcs = new TaskCompletionSource<PassiveCanCaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_gate)
        {
            if (_disposed)
            {
                transportCloser.CloseSuppressingExceptions();
                stopCts.Dispose();
                abortCts.Dispose();
                throw new ObjectDisposedException(nameof(PassiveCanMonitorController));
            }

            if (_isTransportQuarantined || _openInProgress)
            {
                transportCloser.CloseSuppressingExceptions();
                stopCts.Dispose();
                abortCts.Dispose();
                return null;
            }

            previousRun = _activeRun;
            _selectedSessionKey = (workspaceRoot, sessionId);
            runGeneration = ++_generationId;
            ResetDisplayStateLocked(PassiveCanCaptureState.Starting);

            currentRun = new ActiveCaptureRun(
                runGeneration,
                workspaceRoot,
                sessionId,
                stopCts,
                abortCts,
                transportCloser,
                effectiveHardDeadline,
                runTaskTcs.Task);
            _activeRun = currentRun;
            initialSnapshot = BuildSnapshotLocked();
        }

        if (previousRun is not null)
        {
            await ShutdownRunAsync(previousRun, effectiveHardDeadline).ConfigureAwait(false);
        }

        bool stillCurrent;
        lock (_gate)
        {
            stillCurrent = !_disposed && runGeneration == _generationId;
        }

        if (!stillCurrent)
        {
            transportCloser.CloseSuppressingExceptions();
            lock (_gate)
            {
                if (ReferenceEquals(_activeRun, currentRun))
                {
                    _activeRun = null;
                }
            }

            runTaskTcs.TrySetResult(null);
            stopCts.Dispose();
            abortCts.Dispose();
            return null;
        }

        SnapshotChanged?.Invoke(initialSnapshot);

        ISessionStore store = _storeFactory(workspaceRoot);
        PassiveCanCaptureResult? result = null;
        Exception? failure = null;

        try
        {
            result = await PassiveCanCaptureWorkflow.RunAsync(
                transport,
                store,
                sessionId,
                bitrateBps,
                busId,
                transportCloser.Close,
                stopCts.Token,
                abortCts.Token,
                effectiveCleanupDeadline,
                onSnapshot: snap => OnWorkflowSnapshot(runGeneration, snap),
                onProvisionalObservation: obs => OnProvisionalObservation(runGeneration, obs),
                recordingOptions: recordingOptions,
                generationId: runGeneration,
                onClockSegment: clock => OnClockSegment(runGeneration, clock),
                onSessionLockStillHeld: OnSessionLockStillHeld).ConfigureAwait(false);

            runTaskTcs.TrySetResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failure = ex;
            OnWorkflowFailure(runGeneration, ex);
            runTaskTcs.TrySetResult(null);
        }
        finally
        {
            currentRun.TransportCloser.CloseSuppressingExceptions();

            lock (_gate)
            {
                if (ReferenceEquals(_activeRun, currentRun))
                {
                    _activeRun = null;
                }
            }

            FlushPendingProvisional(runGeneration);
            stopCts.Dispose();
            abortCts.Dispose();
        }

        if (failure is not null && failure is not OperationCanceledException)
        {
            // Keep terminal snapshot truthful and bounded; callers observe state via snapshot/result.
        }

        return result;
    }

    /// <summary>
    /// Starts a closed-policy capture after validating composition mode, policy grant, PnP arrival identity,
    /// and mutual-exclusion lease. Ordinary builds stay locked closed-by-default and construct zero physical objects.
    /// </summary>
    public async Task<ClosedPolicyStartResult> StartClosedPolicyCaptureAsync(
        ClosedPolicyHostConfig hostConfig,
        OpenScope scope,
        ClosedPolicyEndpointDescriptor selectedEndpoint,
        string workspaceRoot,
        string sessionId,
        TimeSpan requiredDuration,
        int bitrateBps = 500_000,
        byte busId = 1,
        TimeSpan? cleanupDeadline = null,
        TimeSpan? hardShutdownDeadline = null,
        RecordingOptions? recordingOptions = null,
        string? scenarioId = null)
    {
        ArgumentNullException.ThrowIfNull(hostConfig);
        ArgumentNullException.ThrowIfNull(selectedEndpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        PassiveCanMonitorSnapshot? denialSnapshot = null;
        long generationForOpen;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isTransportQuarantined)
            {
                var quarantineDecision = OpenDecision.Deny(
                    OpenDenialReason.EndpointAmbiguous,
                    _quarantineReason ?? "Transport ownership is quarantined after a blocked close; resolve quarantine before starting again.");
                return new ClosedPolicyStartResult(false, quarantineDecision, null);
            }

            if (_openInProgress || (_activeRun is not null && !IsTerminal(_state)))
            {
                var busyDecision = OpenDecision.Deny(
                    OpenDenialReason.EndpointAmbiguous,
                    "A capture session or open is already in progress; stop it before starting another.");
                return new ClosedPolicyStartResult(false, busyDecision, null);
            }

            _openInProgress = true;
            generationForOpen = _generationId + 1;
        }

        ClosedPolicyOpenResult openResult;
        IClosedPolicyTransport? openedTransport = null;
        IEndpointLease? acquiredLease = null;
        try
        {
            openResult = ClosedPolicyAcquisitionHost.TryOpenRevalidated(
                hostConfig,
                scope,
                selectedEndpoint,
                requiredDuration,
                nextGeneration: generationForOpen);

            if (!openResult.IsAllowed || openResult.Transport is null || openResult.Lease is null)
            {
                lock (_gate)
                {
                    _openInProgress = false;
                    if (!_disposed && _activeRun is null)
                    {
                        _failureStage = openResult.PortOpened ? "PostOpenRevalidation" : "PreOpenAuthorization";
                        _failureDetail = openResult.Decision.Message;
                        if (!IsTerminal(_state))
                        {
                            _state = PassiveCanCaptureState.Idle;
                        }

                        denialSnapshot = BuildSnapshotLocked();
                    }
                }

                if (denialSnapshot is not null)
                {
                    SnapshotChanged?.Invoke(denialSnapshot);
                }

                return new ClosedPolicyStartResult(
                    Started: false,
                    openResult.Decision,
                    CaptureResult: null,
                    PortOpened: openResult.PortOpened,
                    LeaseConflictReason: openResult.LeaseConflictReason);
            }

            openedTransport = openResult.Transport;
            acquiredLease = openResult.Lease;

            if (openedTransport.BytesToRead != 0)
            {
                int staleBytes = openedTransport.BytesToRead;
                openedTransport.Dispose();
                acquiredLease.Dispose();
                string staleDetail = $"Refusing acquisition: {staleBytes} stale byte(s) were already buffered on {selectedEndpoint.CurrentPort}. No input was discarded and no trigger was sent.";
                lock (_gate)
                {
                    _openInProgress = false;
                    if (!_disposed && _activeRun is null)
                    {
                        _failureStage = "StaleInput";
                        _failureDetail = staleDetail;
                        _state = PassiveCanCaptureState.Faulted;
                        denialSnapshot = BuildSnapshotLocked();
                    }
                }

                if (denialSnapshot is not null)
                {
                    SnapshotChanged?.Invoke(denialSnapshot);
                }

                return new ClosedPolicyStartResult(
                    Started: false,
                    OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, staleDetail),
                    CaptureResult: null,
                    PortOpened: true);
            }
        }
        catch
        {
            openedTransport?.Dispose();
            acquiredLease?.Dispose();
            lock (_gate)
            {
                _openInProgress = false;
            }

            throw;
        }

        TimeSpan effectiveCleanupDeadline = cleanupDeadline ?? DefaultShutdownDeadline;
        TimeSpan effectiveHardDeadline = hardShutdownDeadline ?? effectiveCleanupDeadline;

        var transportCloser = new SingleOwnerTransportCloser(openResult.Transport.Dispose);
        var stopCts = new CancellationTokenSource();
        var abortCts = new CancellationTokenSource();
        var runTaskTcs = new TaskCompletionSource<PassiveCanCaptureResult?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var guardedStream = new CancellationGuardedStream(openResult.Transport.BaseStream, abortCts.Token);

        ActiveCaptureRun currentRun;
        long runGeneration;
        PassiveCanMonitorSnapshot initialSnapshot;

        lock (_gate)
        {
            _openInProgress = false;
            if (_disposed || _isTransportQuarantined)
            {
                transportCloser.CloseSuppressingExceptions();
                openResult.Lease.Dispose();
                stopCts.Dispose();
                abortCts.Dispose();
                return new ClosedPolicyStartResult(
                    false,
                    OpenDecision.Deny(OpenDenialReason.EndpointAmbiguous, "Controller was disposed or quarantined before start."),
                    null,
                    openResult.PortOpened);
            }

            _selectedSessionKey = (workspaceRoot, sessionId);
            runGeneration = ++_generationId;
            ResetDisplayStateLocked(PassiveCanCaptureState.Starting);

            currentRun = new ActiveCaptureRun(
                runGeneration,
                workspaceRoot,
                sessionId,
                stopCts,
                abortCts,
                transportCloser,
                effectiveHardDeadline,
                runTaskTcs.Task,
                openResult.Lease,
                hostConfig.LeaseRegistry,
                guardedStream);
            _activeRun = currentRun;
            initialSnapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(initialSnapshot);

        ISessionStore store = _storeFactory(workspaceRoot);
        PassiveCanCaptureResult? result = null;
        try
        {
            result = await PassiveCanCaptureWorkflow.RunAsync(
                guardedStream,
                store,
                sessionId,
                bitrateBps,
                busId,
                transportCloser.Close,
                stopCts.Token,
                abortCts.Token,
                effectiveCleanupDeadline,
                onSnapshot: snap => OnWorkflowSnapshot(runGeneration, snap),
                onProvisionalObservation: obs => OnProvisionalObservation(runGeneration, obs),
                recordingOptions: recordingOptions,
                generationId: runGeneration,
                onClockSegment: clock => OnClockSegment(runGeneration, clock),
                scenarioId: scenarioId,
                onSessionLockStillHeld: OnSessionLockStillHeld).ConfigureAwait(false);

            runTaskTcs.TrySetResult(result);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            OnWorkflowFailure(runGeneration, ex, "CaptureExecution");
            runTaskTcs.TrySetResult(null);
        }
        finally
        {
            currentRun.TransportCloser.CloseSuppressingExceptions();
            if (!openResult.Lease.IsQuarantined)
            {
                openResult.Lease.Dispose();
            }

            lock (_gate)
            {
                if (ReferenceEquals(_activeRun, currentRun))
                {
                    _activeRun = null;
                }
            }

            FlushPendingProvisional(runGeneration);
            stopCts.Dispose();
            abortCts.Dispose();
        }

        return new ClosedPolicyStartResult(
            Started: true,
            openResult.Decision,
            CaptureResult: result,
            PortOpened: true);
    }

    public bool TryResolveQuarantine()
    {
        PassiveCanMonitorSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_disposed || !_isTransportQuarantined)
            {
                return false;
            }

            if (_quarantinedRun is not null &&
                (!_quarantinedRun.CompletionTask.IsCompleted || (_quarantinedRun.GuardedStream?.ActiveReadCount ?? 0) > 0))
            {
                return false;
            }

            if (_quarantinedEndpoint is not null && _quarantinedRegistry is not null)
            {
                _quarantinedRegistry.TryResolveQuarantine(_quarantinedEndpoint.CurrentPort);
                if (!string.IsNullOrWhiteSpace(_quarantinedEndpoint.DeviceInstanceId))
                {
                    _quarantinedRegistry.TryResolveQuarantine(_quarantinedEndpoint.DeviceInstanceId);
                }
            }

            _isTransportQuarantined = false;
            _quarantineReason = null;
            _quarantinedEndpoint = null;
            _quarantinedLease = null;
            _quarantinedRegistry = null;
            _quarantinedRun = null;
            _failureStage = null;
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
        return true;
    }

    public Task NotifyDeviceRemovedAsync(string? portOrDeviceInstanceId = null, TimeSpan? deadline = null) =>
        AbortWithFailureStageAsync(
            stage: "DeviceRemoved",
            detail: string.IsNullOrWhiteSpace(portOrDeviceInstanceId)
                ? "USB endpoint was removed while capture was active."
                : $"USB endpoint '{portOrDeviceInstanceId}' was removed while capture was active.",
            deadline);

    public Task NotifySystemSuspendAsync(TimeSpan? deadline = null) =>
        AbortWithFailureStageAsync(
            stage: "SystemSuspend",
            detail: "System suspend requested; active capture aborted without automatic restart.",
            deadline);

    /// <summary>
    /// Requests a graceful stop of the active capture. Duplicate calls are idempotent and send at most one Stop.
    /// </summary>
    public bool RequestStop(TimeSpan? hardDeadline = null)
    {
        ActiveCaptureRun? run;
        PassiveCanMonitorSnapshot? snapshot = null;

        lock (_gate)
        {
            run = _activeRun;
            if (_disposed || run is null || run.StopRequested || IsTerminal(_state) || _state == PassiveCanCaptureState.Idle)
            {
                return false;
            }

            run.StopRequested = true;
            _stopSent = true;
            if (_state is PassiveCanCaptureState.Starting or PassiveCanCaptureState.Capturing)
            {
                _state = PassiveCanCaptureState.Quiescing;
                snapshot = BuildSnapshotLocked();
            }
        }

        if (snapshot is not null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }

        TimeSpan deadline = hardDeadline ?? run.HardDeadline;
        try
        {
            run.AbortCts.CancelAfter(deadline);
            run.StopCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Run already completed.
        }

        return true;
    }

    /// <summary>
    /// Hard-aborts any active capture and guarantees the transport is closed within <paramref name="deadline"/>.
    /// </summary>
    public Task AbortAsync(TimeSpan? deadline = null) =>
        AbortWithFailureStageAsync("Aborted", "Capture aborted by host.", deadline);

    private async Task AbortWithFailureStageAsync(string stage, string detail, TimeSpan? deadline)
    {
        ActiveCaptureRun? run;
        long shownGeneration;
        PassiveCanMonitorSnapshot? snapshot = null;

        lock (_gate)
        {
            run = _activeRun;
            if (run is null)
            {
                return;
            }

            shownGeneration = ++_generationId;
            _activeRun = null;
            _failureStage = stage;
            _failureDetail ??= detail;
            if (!IsTerminal(_state))
            {
                _state = _confirmedObservationCount > 0
                    ? PassiveCanCaptureState.Incomplete
                    : PassiveCanCaptureState.Faulted;
                _hasUnknownTail = true;
                snapshot = BuildSnapshotLocked();
            }
        }

        if (snapshot is not null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }

        await ShutdownRunAsync(run, deadline ?? DefaultShutdownDeadline, stage, shownGeneration).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        ActiveCaptureRun? run;
        long shownGeneration;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            shownGeneration = ++_generationId;
            run = _activeRun;
            _activeRun = null;
        }

        if (run is not null)
        {
            await ShutdownRunAsync(run, DefaultShutdownDeadline, "Disposed", shownGeneration).ConfigureAwait(false);
        }
    }

    /// <param name="shownGeneration">
    /// The generation under which <paramref name="run"/> is still the capture on display, or null when another session
    /// has already replaced it. How the run ended is shown only in that generation.
    /// </param>
    private async Task ShutdownRunAsync(
        ActiveCaptureRun run,
        TimeSpan deadline,
        string stage = "Shutdown",
        long? shownGeneration = null)
    {
        try
        {
            run.AbortCts.CancelAfter(deadline);
            run.StopCts.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        bool completedWithinDeadline = false;
        try
        {
            await run.CompletionTask.WaitAsync(deadline).ConfigureAwait(false);
            completedWithinDeadline = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try
            {
                run.AbortCts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            run.TransportCloser.CloseSuppressingExceptions();

            // Give the worker a brief grace window after explicit close to unwind a cancelled read.
            try
            {
                TimeSpan grace = deadline < TimeSpan.FromMilliseconds(250) ? deadline : TimeSpan.FromMilliseconds(250);
                await run.CompletionTask.WaitAsync(grace).ConfigureAwait(false);
                completedWithinDeadline = true;
            }
            catch (Exception)
            {
                completedWithinDeadline = false;
            }
        }
        finally
        {
            run.TransportCloser.CloseSuppressingExceptions();
        }

        if (completedWithinDeadline && run.GuardedStream is not null)
        {
            completedWithinDeadline = await run.GuardedStream.WaitForReadsToDrainAsync(deadline).ConfigureAwait(false);
        }

        if (completedWithinDeadline)
        {
            if (run.Lease is { IsQuarantined: false })
            {
                run.Lease.Dispose();
            }

            return;
        }

        string reason = $"Transport close failed to unblock pending read within {deadline.TotalMilliseconds:F0} ms; endpoint ownership quarantined.";
        run.Lease?.MarkQuarantined(reason);

        PassiveCanMonitorSnapshot? quarantinedSnapshot = null;
        lock (_gate)
        {
            _isTransportQuarantined = true;
            _quarantineReason = reason;
            _quarantinedEndpoint = run.Lease?.Endpoint;
            _quarantinedLease = run.Lease;
            _quarantinedRegistry = run.LeaseRegistry;
            _quarantinedRun = run;

            // The quarantine belongs to the controller, but the outcome belongs to the old run: a session selected
            // while the shutdown was waiting must not show it as its own.
            if (shownGeneration == _generationId)
            {
                _failureStage ??= stage;
                _failureDetail = reason;
                _hasUnknownTail = true;
                if (!IsTerminal(_state))
                {
                    _state = _confirmedObservationCount > 0
                        ? PassiveCanCaptureState.Incomplete
                        : PassiveCanCaptureState.Faulted;
                }
            }

            if (!_disposed)
            {
                quarantinedSnapshot = BuildSnapshotLocked();
            }
        }

        if (quarantinedSnapshot is not null)
        {
            SnapshotChanged?.Invoke(quarantinedSnapshot);
        }
    }

    // Not tied to a generation: the recorder keeps its lock whichever session is shown now.
    private void OnSessionLockStillHeld(Task lockRelease)
    {
        PassiveCanMonitorSnapshot? snapshot;
        lock (_gate)
        {
            _heldSessionLocks.Add(lockRelease);
            snapshot = _disposed ? null : BuildSnapshotLocked();
        }

        if (snapshot is not null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }

        _ = lockRelease.ContinueWith(
            OnSessionLockReleased,
            CancellationToken.None,
            TaskContinuationOptions.None,
            TaskScheduler.Default);
    }

    private void OnSessionLockReleased(Task lockRelease)
    {
        PassiveCanMonitorSnapshot? snapshot;
        lock (_gate)
        {
            _heldSessionLocks.Remove(lockRelease);
            snapshot = _disposed ? null : BuildSnapshotLocked();
        }

        if (snapshot is not null)
        {
            SnapshotChanged?.Invoke(snapshot);
        }
    }

    private void OnWorkflowSnapshot(long generationId, PassiveCanCaptureSnapshot workflowSnapshot)
    {
        PassiveCanMonitorSnapshot? uiSnapshot;
        lock (_gate)
        {
            if (_disposed || generationId != _generationId)
            {
                return;
            }

            _state = workflowSnapshot.State;
            _startSent = workflowSnapshot.StartSent;
            _stopSent = workflowSnapshot.StopSent;
            _hostDeliveredBytes = workflowSnapshot.HostDeliveredBytes;
            if (workflowSnapshot.CommittedCursor > _confirmedCommitCursor)
            {
                _confirmedCommitCursor = workflowSnapshot.CommittedCursor;
            }

            _confirmedObservationCount = Math.Max(_confirmedObservationCount, workflowSnapshot.CommittedObservationCount);
            _confirmedQualityEventCount = Math.Max(_confirmedQualityEventCount, workflowSnapshot.CommittedQualityEventCount);
            _provisionalFrameCount = Math.Max(_provisionalFrameCount, workflowSnapshot.ProvisionalFrameCount);
            _knownLostCount = Math.Max(_knownLostCount, workflowSnapshot.KnownLostCount);
            _hasUnknownLoss = _hasUnknownLoss || workflowSnapshot.HasUnknownLoss;
            _hasUnknownTail = _hasUnknownTail || workflowSnapshot.HasUnknownTail;
            _completeness = workflowSnapshot.Completeness ?? _completeness;
            _operationalOutcome = workflowSnapshot.OperationalOutcome ?? _operationalOutcome;
            _finalizationConfirmed = _finalizationConfirmed || workflowSnapshot.FinalizationConfirmed;
            if (!string.IsNullOrWhiteSpace(workflowSnapshot.FailureDetail))
            {
                _failureDetail = workflowSnapshot.FailureDetail;
            }

            uiSnapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(uiSnapshot);
    }

    private void OnWorkflowFailure(long generationId, Exception ex, string? stage = null)
    {
        PassiveCanMonitorSnapshot? uiSnapshot;
        lock (_gate)
        {
            if (_disposed || generationId != _generationId || IsTerminal(_state))
            {
                return;
            }

            _state = _confirmedObservationCount > 0
                ? PassiveCanCaptureState.Incomplete
                : PassiveCanCaptureState.Faulted;
            _hasUnknownTail = true;
            _failureStage ??= stage ?? "CaptureExecution";
            _failureDetail ??= ex.Message;
            uiSnapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(uiSnapshot);
    }

    private void OnClockSegment(long generationId, ClockSegment clock)
    {
        lock (_gate)
        {
            if (generationId == _generationId)
            {
                _liveTickFrequencyHz = clock.TickFrequencyHz;
            }
        }
    }

    private void OnProvisionalObservation(long generationId, RawObservationEvent obs)
    {
        if (!string.Equals(obs.Payload.FormatId, CanRawEnvelopeV1.FormatId, StringComparison.Ordinal))
        {
            return;
        }

        CanRawEnvelopeV1 envelope;
        try
        {
            envelope = CanRawEnvelopeV1.Decode(obs.Payload);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException)
        {
            return;
        }

        var row = new CanFrameDisplayRow(
            AppendIndex: -(obs.SourceSequence ?? 0),
            Segment: "live",
            Ticks: obs.Timestamp.Ticks.ToString(CultureInfo.InvariantCulture),
            Bus: envelope.BusId.ToString(CultureInfo.InvariantCulture),
            Id: envelope.IsExtended
                ? $"0x{envelope.CanId:X8}"
                : $"0x{envelope.CanId:X3}",
            Flags: (envelope.IsExtended ? "EXT" : "STD")
                + (envelope.IsRemoteRequest ? " RTR" : string.Empty)
                + (envelope.IsErrorFrame ? " ERR" : string.Empty),
            Dlc: envelope.Dlc.ToString(CultureInfo.InvariantCulture),
            Bytes: HexBytes(envelope.Data.AsSpan()),
            Count: "-",
            Rate: "provisional",
            Quality: "Provisional (unconfirmed)");

        bool flushNow = false;
        bool scheduleNow = false;

        lock (_gate)
        {
            if (_disposed || generationId != _generationId)
            {
                return;
            }

            _pendingProvisionalBatch.Add(row);
            long now = Stopwatch.GetTimestamp();
            _liveIds.Add(envelope, obs.Timestamp.SegmentId, obs.Timestamp.Ticks, _liveTickFrequencyHz);
            _lastFrameTimestamp = now;
            long elapsedTicks = now - _lastFlushTimestamp;
            long minIntervalTicks = (long)(_coalesceInterval.TotalSeconds * Stopwatch.Frequency);

            if (_coalesceInterval == TimeSpan.Zero || _lastFlushTimestamp == 0 || elapsedTicks >= minIntervalTicks)
            {
                flushNow = true;
                _lastFlushTimestamp = now;
                _flushScheduled = false;
            }
            else if (!_flushScheduled)
            {
                _flushScheduled = true;
                scheduleNow = true;
            }
        }

        if (flushNow)
        {
            FlushPendingProvisional(generationId);
        }
        else if (scheduleNow)
        {
            if (_scheduleFlush is not null)
            {
                _scheduleFlush(() => FlushPendingProvisional(generationId), _coalesceInterval);
            }
            else
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(_coalesceInterval).ConfigureAwait(false);
                    FlushPendingProvisional(generationId);
                });
            }
        }
    }

    private void FlushPendingProvisional(long generationId)
    {
        PassiveCanMonitorSnapshot? snapshot = null;
        lock (_gate)
        {
            if (_disposed)
            {
                _flushScheduled = false;
                _pendingProvisionalBatch.Clear();
                return;
            }

            if (generationId != _generationId)
            {
                return;
            }

            _flushScheduled = false;
            if (_pendingProvisionalBatch.Count == 0)
            {
                return;
            }

            foreach (CanFrameDisplayRow row in _pendingProvisionalBatch)
            {
                if (_provisionalRows.Count >= MaxRecentProvisionalRows)
                {
                    _provisionalRows.Dequeue();
                }

                _provisionalRows.Enqueue(row);

                if (byte.TryParse(row.Bus, NumberStyles.None, CultureInfo.InvariantCulture, out byte busId))
                {
                    uint canId = uint.TryParse(row.Id.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint parsed)
                        ? parsed
                        : 0U;
                    var key = new CanFrameKey(
                        string.Empty,
                        0,
                        busId,
                        row.Flags.StartsWith("EXT", StringComparison.Ordinal),
                        canId,
                        row.Flags.Contains("RTR", StringComparison.Ordinal)
                            ? CanFrameType.RemoteRequest
                            : row.Flags.Contains("ERR", StringComparison.Ordinal)
                                ? CanFrameType.Error
                                : CanFrameType.Data);
                    if (_provisionalKeyCounts.TryGetValue(key, out int count))
                    {
                        _provisionalKeyCounts[key] = count + 1;
                    }
                    else if (_provisionalKeyCounts.Count < MaxProvisionalKeys)
                    {
                        _provisionalKeyCounts[key] = 1;
                    }
                    else
                    {
                        _provisionalOverflowKeyCount++;
                    }
                }
            }

            _pendingProvisionalBatch.Clear();
            _lastFlushTimestamp = Stopwatch.GetTimestamp();
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    private void ResetDisplayStateLocked(PassiveCanCaptureState nextState)
    {
        _state = nextState;
        _startSent = false;
        _stopSent = false;
        _hostDeliveredBytes = 0;
        _confirmedCommitCursor = 0;
        _confirmedObservationCount = 0;
        _confirmedQualityEventCount = 0;
        _provisionalFrameCount = 0;
        _provisionalOverflowKeyCount = 0;
        _knownLostCount = 0;
        _hasUnknownLoss = false;
        _hasUnknownTail = false;
        _completeness = null;
        _operationalOutcome = null;
        _finalizationConfirmed = false;
        _failureDetail = null;
        _failureStage = null;
        _provisionalKeyCounts.Clear();
        _provisionalRows.Clear();
        _pendingProvisionalBatch.Clear();
        _flushScheduled = false;
        _lastFlushTimestamp = 0;
        _liveIds.Clear();
        _liveTickFrequencyHz = 0;
        _lastFrameTimestamp = 0;
    }

    private PassiveCanMonitorSnapshot BuildSnapshotLocked() =>
        new(
            _state,
            _generationId,
            _selectedSessionKey?.WorkspaceRoot,
            _selectedSessionKey?.SessionId,
            PhysicalModeLocked,
            _startSent,
            _stopSent,
            _hostDeliveredBytes,
            _confirmedCommitCursor,
            _confirmedObservationCount,
            _confirmedQualityEventCount,
            _provisionalFrameCount,
            _provisionalOverflowKeyCount,
            _knownLostCount,
            _hasUnknownLoss,
            _hasUnknownTail,
            _completeness,
            _operationalOutcome,
            _finalizationConfirmed,
            _failureDetail,
            [.. _provisionalRows],
            _isTransportQuarantined,
            _failureStage,
            _heldSessionLocks.Count > 0);

    private static bool SameKey(
        (string WorkspaceRoot, string SessionId)? a,
        (string WorkspaceRoot, string SessionId)? b) =>
        a is null || b is null
            ? a is null && b is null
            : string.Equals(a.Value.WorkspaceRoot, b.Value.WorkspaceRoot, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Value.SessionId, b.Value.SessionId, StringComparison.Ordinal);

    private static bool IsTerminal(PassiveCanCaptureState state) =>
        state is PassiveCanCaptureState.Complete or PassiveCanCaptureState.Incomplete or PassiveCanCaptureState.Faulted;

    private static string HexBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var parts = new string[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            parts[i] = bytes[i].ToString("X2", CultureInfo.InvariantCulture);
        }

        return string.Join(' ', parts);
    }

    private sealed class ActiveCaptureRun(
        long generationId,
        string workspaceRoot,
        string sessionId,
        CancellationTokenSource stopCts,
        CancellationTokenSource abortCts,
        SingleOwnerTransportCloser transportCloser,
        TimeSpan hardDeadline,
        Task<PassiveCanCaptureResult?> completionTask,
        IEndpointLease? lease = null,
        IEndpointLeaseRegistry? leaseRegistry = null,
        CancellationGuardedStream? guardedStream = null)
    {
        public long GenerationId { get; } = generationId;
        public string WorkspaceRoot { get; } = workspaceRoot;
        public string SessionId { get; } = sessionId;
        public CancellationTokenSource StopCts { get; } = stopCts;
        public CancellationTokenSource AbortCts { get; } = abortCts;
        public SingleOwnerTransportCloser TransportCloser { get; } = transportCloser;
        public TimeSpan HardDeadline { get; } = hardDeadline;
        public Task<PassiveCanCaptureResult?> CompletionTask { get; } = completionTask;
        public IEndpointLease? Lease { get; } = lease;
        public IEndpointLeaseRegistry? LeaseRegistry { get; } = leaseRegistry;
        public CancellationGuardedStream? GuardedStream { get; } = guardedStream;
        public bool StopRequested { get; set; }
    }
}
