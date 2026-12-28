using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using OpenVehicleLab.Desktop.Controls;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Controls.Instruments;
using OpenVehicleLab.Desktop.Lifecycle;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// Live values from the simulator or, in the car build, from the car reader. One instance serves one fixed source.
/// Delegates adapter/recording lifecycle ownership to <see cref="AcquisitionLifecycleController"/>
/// so tab switching (<see cref="FrameworkElement.Unloaded"/>/<see cref="FrameworkElement.Loaded"/>)
/// detaches and resyncs UI state without cancelling active recordings, and delegates per-channel
/// identity, monotonic freshness, live chart building, and bounded UI coalescing to <c>OVL-D2</c> primitives.
/// </summary>
public partial class AcquisitionMonitor : UserControl, IDisposable
{
    public const int RollingChartPointCap = ChannelFreshnessTracker.RollingChartPointCap;


    private readonly List<ElmMonitorChannelItem> _allChannels = [];
    private readonly List<string> _capturedDtcLabels = [];
    private readonly DispatcherTimer _ageRefreshTimer;
    private readonly DispatcherTimer _coalesceFlushTimer;
    private readonly AcquisitionTruthfulnessTracker _truthfulnessTracker;
    private readonly ChannelFreshnessTracker _freshnessTracker;
    private readonly ChannelCapabilityTracker _capabilityTracker = new();
    private readonly ConcurrentDictionary<MeasurementChannelKey, DiagnosticEvidenceReference?> _channelCommittedRefs = new();
    private readonly ConcurrentDictionary<MeasurementChannelKey, ElmExchangeTiming?> _channelTimings = new();
    private readonly BoundedUiUpdateCoalescer _uiCoalescer;
    private readonly ElmAcquisitionSessionRunner _runner;
    private readonly AcquisitionLifecycleController _controller;

    private readonly ElmConnectionProfile _profile;
    private readonly AcquisitionSourceKind _liveSourceKind;
    private readonly string _sourceNoun;
    private readonly Dictionary<string, bool> _dtcReadSucceeded = new(StringComparer.Ordinal);
    private readonly ReadingRate _readingRate = new();
    private string _focusText = string.Empty;
    private AcquisitionSourceKind _activeSourceKind;
    private Action? _scheduledCoalesceCallback;
    private long _coalesceScheduleEpoch;
    private long _uiSessionGeneration;
    private CancellationTokenSource? _sessionSwitchCts;
    private TaskCompletionSource? _activeRecordingTcs;
    private Task? _activeRecordingTask;
    private string? _activeWorkspace;
    private string? _lastSessionId;
    private string? _lastWorkspaceRoot;

    internal string? LastSessionId => _lastSessionId;

    internal string? LastWorkspaceRoot => _lastWorkspaceRoot;
    private int _observationCounter;
    private long _uiTerminalGeneration;
    private bool _disposed;

    public AcquisitionMonitor()
        : this(ElmConnectionProfile.CreateSimulator(), transportFactory: null)
    {
    }

    internal AcquisitionMonitor(ElmConnectionProfile profile, Func<IElmTextTransport>? transportFactory)
    {
        _profile = profile;
        TransportFactory = transportFactory;
        _liveSourceKind = profile.Target switch
        {
            CarReaderTarget.Car => AcquisitionSourceKind.LiveCar,
            CarReaderTarget.BenchPretendCar => AcquisitionSourceKind.BenchPretendCar,
            _ => AcquisitionSourceKind.SyntheticSimulator,
        };
        _activeSourceKind = _liveSourceKind;
        _sourceNoun = profile.Target switch
        {
            CarReaderTarget.Car => "car",
            CarReaderTarget.BenchPretendCar => "pretend car",
            _ => "simulator",
        };
        _truthfulnessTracker = new AcquisitionTruthfulnessTracker(_liveSourceKind);
        InitializeComponent();
        if (profile.IsCarReader)
        {
            ApplyCarWording();
        }

        _ageRefreshTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(500),
        };
        _ageRefreshTimer.Tick += (_, _) => UpdateAgeDisplay();

        _coalesceFlushTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        _coalesceFlushTimer.Tick += OnCoalesceFlushTimerTick;

        long ReadMonotonicTicks() => (MonotonicTickProvider ?? Stopwatch.GetTimestamp)();

        _freshnessTracker = new ChannelFreshnessTracker(
            initialAcquisitionContext: "idle",
            rollingPointCap: RollingChartPointCap,
            monotonicTickProvider: ReadMonotonicTicks,
            monotonicTickFrequencyHz: Stopwatch.Frequency);

        _uiCoalescer = new BoundedUiUpdateCoalescer(
            minFlushInterval: TimeSpan.FromMilliseconds(50),
            onFlush: OnCoalescedFlushOnUi,
            scheduleFlush: ScheduleCoalescedFlush,
            monotonicTickProvider: ReadMonotonicTicks,
            monotonicTickFrequencyHz: Stopwatch.Frequency);

        _runner = new ElmAcquisitionSessionRunner(
            sessionStoreFactory: ws => SessionStoreFactory?.Invoke(ws) ?? new SqliteSessionStore(ws),
            profile: _profile,
            asyncTransportFactory: token => AsyncTransportFactory?.Invoke(token) ?? Task.FromResult(TransportFactory?.Invoke() ?? (_profile.IsCarReader
                ? throw new InvalidOperationException("No car reader link is configured.")
                : SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9))));
        _controller = new AcquisitionLifecycleController(_runner);
        _controller.SnapshotChanged += OnControllerSnapshotChanged;
        _controller.ObservationReceived += OnControllerObservationReceived;
        _controller.AttachUi();

        InitializeDefaultChannels();
        ApplyTruthfulnessSnapshot(_truthfulnessTracker.Current);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public bool IsRecording => _controller.IsRecording;
    internal bool IsDisposed => _disposed;
    internal bool IsConnected => _controller.GetSnapshot().IsConnected;
    public AcquisitionStatusSnapshot CurrentStatus => _truthfulnessTracker.Current;

    internal bool IsLifecycleActive => _controller.State is AcquisitionLifecycleState.Connecting
        or AcquisitionLifecycleState.Starting
        or AcquisitionLifecycleState.Recording
        or AcquisitionLifecycleState.Stopping
        or AcquisitionLifecycleState.Draining
        or AcquisitionLifecycleState.Finalizing;

    internal AcquisitionLifecycleState LifecycleState => _controller.State;
    internal AcquisitionLifecycleController LifecycleController => _controller;
    internal ChannelFreshnessTracker FreshnessTracker => _freshnessTracker;
    internal ChannelCapabilityTracker CapabilityTracker => _capabilityTracker;
    internal BoundedUiUpdateCoalescer UiCoalescer => _uiCoalescer;

    /// <summary>Where car recordings go while no workspace is open.</summary>
    internal static string DefaultCarWorkspace =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVehicleLab-car-workspace");

    internal int? OneTimeReadsLeft => _controller.OneTimeReadsLeft;

    internal (double Volts, int Number)? BatteryReading => _controller.BatteryReading;

    internal IReadOnlyList<string> LinkNotes => _controller.LinkNotes;

    /// <summary>For an owner that connects, records and stops itself. The values and the chart stay.</summary>
    internal void HideCommands() => CommandBar.Visibility = SelectionBar.Visibility = ViewCapturedFaultsButton.Visibility = Visibility.Collapsed;

    internal long UiSessionGeneration => Volatile.Read(ref _uiSessionGeneration);
    internal Func<long>? MonotonicTickProvider { get; set; }

    internal ParameterCapabilityView? GetCapabilityView(byte service, byte parameter) =>
        _capabilityTracker.GetView(service, parameter);

    internal event Action<AcquisitionStatusSnapshot>? StatusChanged;
    internal Func<IElmTextTransport>? TransportFactory { get; set; }

    /// <summary>For a link that takes long to connect, so that closing can cancel it. Used instead of <see cref="TransportFactory"/> when set.</summary>
    internal Func<CancellationToken, Task<IElmTextTransport>>? AsyncTransportFactory { get; set; }

    internal Func<string, ISessionStore>? SessionStoreFactory { get; set; }
    internal Task? ActiveRecordingTask => _activeRecordingTask;

    internal Action<string, string>? OpenCapturedSession { get; set; }
    internal Action<string, string>? InspectCapturedEvidence { get; set; }
    internal Action<string, string, long>? InspectChannelEvidence { get; set; }
    internal Action<string, string>? OpenCapturedFaults { get; set; }

    public void SetWorkspaceRoot(string? workspaceRoot)
    {
        _activeWorkspace = workspaceRoot;
    }

    /// <summary>Marks this moment in the recording. False when nothing is being recorded.</summary>
    internal bool MarkEvent() => !_disposed && _controller.State == AcquisitionLifecycleState.Recording
        && _controller.MarkEvent(EventBookmarkKind.ManualMark);

    private void MarkEventButton_Click(object sender, RoutedEventArgs e) => MarkEvent();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (MarkKey.IsPress(e) && MarkEvent())
        {
            e.Handled = true;
        }

        base.OnKeyDown(e);
    }

    public async Task ConnectSimulatorAsync()
    {
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        AcquisitionLifecycleSnapshot current = _controller.GetSnapshot();
        if (_controller.IsRecording || current.IsConnected)
        {
            await DisconnectSimulatorAsync().ConfigureAwait(true);
            return;
        }

        if (current.State == AcquisitionLifecycleState.Connecting)
        {
            return;
        }

        ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Connecting));
        SetControlsForLifecycleState(AcquisitionLifecycleState.Connecting, ElmAcquisitionState.Connecting);
        AcqQualityText.Text = _profile.IsCarReader
            ? $"Checking the {(_profile.IsGenericAdapter ? "adapter" : "car reader")}, then asking the {_sourceNoun} which values it supports..."
            : "Running allowlisted ELM/STN setup (ATZ..ATDPN) and PID capability discovery...";

        try
        {
            await _controller.ConnectAsync().ConfigureAwait(true);
            if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
            {
                return;
            }

            AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
            if (snap.IsUiAttached)
            {
                ApplyDiscoveryResults(snap);
                if (_freshnessTracker.TrackedChannelCount > 0)
                {
                    _freshnessTracker.MarkAcquisitionStopped();
                }

                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                    ElmAcquisitionState.Ready,
                    snap.AdapterIdentity,
                    snap.ProtocolDescription,
                    snap.DiscoveredSupportedPids.Count));
                SetControlsForLifecycleState(snap.State, snap.AdapterState);
                AcqQualityText.Text = $"Connected to {_sourceNoun.ToUpperInvariant()}: {snap.AdapterIdentity} (Protocol {snap.ProtocolDescription}).";
                UpdateSelectedChannelDisplay();
                DrawRollingChartForSelectedChannel();
            }
        }
        catch (OperationCanceledException)
        {
            if (!_disposed && _controller.State != AcquisitionLifecycleState.Disposed && _controller.IsUiAttached)
            {
                AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                    snap.AdapterState,
                    errorDetail: snap.LastError));
                SetControlsForLifecycleState(snap.State, snap.AdapterState);
                AcqQualityText.Text = snap.LastError ?? $"Connection to the {_sourceNoun} was cancelled.";
            }
        }
        catch (ObjectDisposedException)
        {
            // Shutdown/disposal raced with connect.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && _controller.State != AcquisitionLifecycleState.Disposed && _controller.IsUiAttached)
            {
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                    ElmAcquisitionState.Faulted,
                    errorDetail: ex.Message));
                AcqQualityText.Text = $"Connection to the {_sourceNoun} failed: {ex.Message}";
                SetControlsForLifecycleState(AcquisitionLifecycleState.Faulted, ElmAcquisitionState.Faulted);
            }
        }
    }

    public async Task StartRecordingAsync(int? maxCycles = null, TimeSpan? pollInterval = null)
    {
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        AcquisitionLifecycleSnapshot preSnap = _controller.GetSnapshot();
        if (!preSnap.IsConnected || _controller.IsRecording || preSnap.State == AcquisitionLifecycleState.Connecting)
        {
            return;
        }

        ElmApprovedOperation[] selectedOps = _allChannels
            .Where(static c => !c.IsDynamicResponderEntry && c.IsSelectedForPolling)
            .Select(static c => c.Operation)
            .ToArray();
        _focusText = !_profile.IsGenericAdapter ? string.Empty
            : ElmObservationSource.IsFocus(_profile, selectedOps.Length) ? " (every chosen value read each round)"
            : " (choose 4 values or fewer to read each one every round)";
        if (selectedOps.Length == 0)
        {
            AcqQualityText.Text = "Select at least one value on the left before starting recording.";
            return;
        }

        string workspace = string.IsNullOrWhiteSpace(_activeWorkspace)
            ? _profile.IsCarReader
                ? DefaultCarWorkspace
                : Path.Combine(Path.GetTempPath(), "ovl-elm-sim")
            : _activeWorkspace;
        Directory.CreateDirectory(workspace);
        string prefix = _profile.Target switch
        {
            CarReaderTarget.Car => "car",
            CarReaderTarget.BenchPretendCar => "bench-car",
            _ => "sim-elm",
        };
        string sessionId = $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

        ResetChannelsForNewSession(sessionId);
        if (!preSnap.DiscoveryObservations.IsDefaultOrEmpty)
        {
            ApplyDiscoveryResults(preSnap);
        }
        _capturedDtcLabels.Clear();
        _dtcReadSucceeded.Clear();
        _readingRate.Clear();
        _observationCounter = 0;
        _lastSessionId = sessionId;
        _lastWorkspaceRoot = workspace;
        AcqDtcSummaryText.Text = "Captured DTCs: polling stored, pending, and permanent codes...";

        var runTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeRecordingTcs = runTcs;
        _activeRecordingTask = runTcs.Task;

        if (preSnap.IsUiAttached)
        {
            _ageRefreshTimer.Start();
        }

        ApplyTruthfulnessSnapshot(_truthfulnessTracker.BeginRecording(workspace, sessionId));
        SetControlsForLifecycleState(AcquisitionLifecycleState.Starting, ElmAcquisitionState.Recording);
        UpdateSelectedChannelDisplay();
        DrawRollingChartForSelectedChannel();
        AcqQualityText.Text = $"Recording from the {_sourceNoun} for session '{sessionId}' (live previews are unconfirmed until SQLite finalization).";

        try
        {
            await _controller.StartRecordingAsync(
                selectedOps,
                workspace,
                sessionId,
                pollInterval ?? (_profile.IsCarReader ? TimeSpan.Zero : TimeSpan.FromMilliseconds(250)),
                maxCycles ?? (_profile.IsCarReader ? _profile.MaxCycles : 25),
                RecordingOptions.Default).ConfigureAwait(true);

            long runGeneration = _controller.Generation;
            Task? workerTask = _controller.LastRecordingWorkerTask;
            _ = ObserveRecordingExitAsync(workerTask, runGeneration, runTcs);
        }
        catch (OperationCanceledException)
        {
            runTcs.TrySetResult();
            if (!_disposed && _controller.State != AcquisitionLifecycleState.Disposed && _controller.IsUiAttached)
            {
                ResyncFromControllerSnapshot(_controller.GetSnapshot());
            }
        }
        catch (ObjectDisposedException)
        {
            runTcs.TrySetResult();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            runTcs.TrySetResult();
            if (!_disposed && _controller.State != AcquisitionLifecycleState.Disposed && _controller.IsUiAttached)
            {
                AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
                ResyncFromControllerSnapshot(snap);
                if (_truthfulnessTracker.Current.PersistenceState == AcquisitionPersistenceState.PreviewOnlyPending)
                {
                    _ageRefreshTimer.Stop();
                    _coalesceFlushTimer.Stop();
                    _uiCoalescer.FlushPending();
                    _freshnessTracker.MarkAcquisitionStopped();
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.CompleteRecording(null, ex.Message, snap.AdapterState));
                    SetControlsForLifecycleState(snap.State, snap.AdapterState);
                    UpdateSelectedChannelDisplay();
                    DrawRollingChartForSelectedChannel();
                }
            }
        }
    }

    public async Task StopRecordingAsync()
    {
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (_controller.IsRecording)
        {
            ApplyTruthfulnessSnapshot(_truthfulnessTracker.MarkStopping());
            SetControlsForLifecycleState(AcquisitionLifecycleState.Stopping, ElmAcquisitionState.Stopping);
        }

        try
        {
            await _controller.StopRecordingAsync().ConfigureAwait(true);
        }
        catch (ObjectDisposedException)
        {
            // Shutdown/disposal raced with stop.
        }
        catch (InvalidOperationException)
        {
            // Controller was not in a stoppable state.
        }
    }

    public async Task DisconnectSimulatorAsync()
    {
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (_controller.IsRecording)
        {
            await StopRecordingAsync().ConfigureAwait(true);
        }

        _ageRefreshTimer.Stop();
        _coalesceFlushTimer.Stop();
        _uiCoalescer.FlushPending();
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        try
        {
            await _controller.DisconnectAsync().ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (!_disposed && _controller.State != AcquisitionLifecycleState.Disposed && _controller.IsUiAttached)
        {
            if (_freshnessTracker.TrackedChannelCount > 0)
            {
                _freshnessTracker.MarkAcquisitionStopped();
            }

            ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Disconnected));
            SetControlsForLifecycleState(AcquisitionLifecycleState.Idle, ElmAcquisitionState.Disconnected);
            UpdateSelectedChannelDisplay();
            DrawRollingChartForSelectedChannel();
        }
    }

    public async Task<AcquisitionShutdownOutcome> ShutdownAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        _disposed = true;
        CancelPendingSessionWork();
        _ageRefreshTimer.Stop();
        _controller.DetachUi();
        try
        {
            return await _controller.ShutdownAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _activeRecordingTcs?.TrySetResult();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelPendingSessionWork();
        _ageRefreshTimer.Stop();
        _controller.DetachUi();
        _activeRecordingTcs?.TrySetResult();
        TriggerFireAndForgetShutdown();
        GC.SuppressFinalize(this);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        _uiCoalescer.Reset();
        AcquisitionLifecycleSnapshot snapshot = _controller.AttachUi();
        ResyncFromControllerSnapshot(snapshot);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Tab switch / visual unload detaches UI notifications first so concurrent workers see
        // IsUiAttached == false before resetting the coalescer and stopping UI-only timers.
        _controller.DetachUi();
        Interlocked.Increment(ref _coalesceScheduleEpoch);
        _ageRefreshTimer.Stop();
        _coalesceFlushTimer.Stop();
        Volatile.Write(ref _scheduledCoalesceCallback, null);
        _uiCoalescer.Reset();
    }

    private void OnControllerSnapshotChanged(AcquisitionLifecycleSnapshot snapshot)
    {
        if (_disposed || snapshot.State == AcquisitionLifecycleState.Disposed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        long expectedUiGen = Volatile.Read(ref _uiSessionGeneration);
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (expectedUiGen != Volatile.Read(ref _uiSessionGeneration))
            {
                return;
            }

            HandleSnapshotOnUi(snapshot);
        });
    }

    private void OnControllerObservationReceived(ElmAcquisitionObservation observation)
    {
        if (_disposed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
        long emittedGeneration = snap.Generation;
        if (_uiTerminalGeneration >= emittedGeneration)
        {
            return;
        }

        if (observation.Operation.ExpectedService == 0x01 && observation.Measurement?.Value is not null)
        {
            _readingRate.Add(observation.RelativeTimestampTicks);
        }

        long expectedUiGen = Volatile.Read(ref _uiSessionGeneration);
        if (observation.Operation.ExpectedService is 0x03 or 0x07 or 0x0A)
        {
            if (snap.IsUiAttached)
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (expectedUiGen != Volatile.Read(ref _uiSessionGeneration))
                    {
                        return;
                    }

                    HandleDtcObservationOnUi(emittedGeneration, observation);
                });
            }

            return;
        }

        if (observation.Operation.ExpectedService == 0x01 && !string.IsNullOrWhiteSpace(snap.ActiveSessionId))
        {
            _capabilityTracker.IngestObservation(observation);
            var key = MeasurementChannelKey.FromObservation(observation, snap.ActiveSessionId);
            _freshnessTracker.TryRecordObservation(key, observation, out _, hostReceiptUtcOverride: observation.ObservedUtc);

            if (snap.IsUiAttached)
            {
                _uiCoalescer.Enqueue(key, observation);
            }
        }
    }

    private void ScheduleCoalescedFlush(Action flushCallback, TimeSpan delay)
    {
        if (_disposed || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        long expectedEpoch = Volatile.Read(ref _coalesceScheduleEpoch);
        long expectedUiGen = Volatile.Read(ref _uiSessionGeneration);
        Volatile.Write(ref _scheduledCoalesceCallback, flushCallback);
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_disposed
                || !_controller.IsUiAttached
                || Dispatcher.HasShutdownStarted
                || Volatile.Read(ref _coalesceScheduleEpoch) != expectedEpoch
                || Volatile.Read(ref _uiSessionGeneration) != expectedUiGen)
            {
                return;
            }

            if (delay <= TimeSpan.Zero)
            {
                _coalesceFlushTimer.Stop();
                Action? cb = Volatile.Read(ref _scheduledCoalesceCallback);
                cb?.Invoke();
            }
            else
            {
                _coalesceFlushTimer.Stop();
                _coalesceFlushTimer.Interval = delay;
                _coalesceFlushTimer.Start();
            }
        });
    }

    private void OnCoalesceFlushTimerTick(object? sender, EventArgs e)
    {
        _coalesceFlushTimer.Stop();
        if (_disposed || !_controller.IsUiAttached || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        Action? cb = Volatile.Read(ref _scheduledCoalesceCallback);
        cb?.Invoke();
    }

    private void OnCoalescedFlushOnUi(IReadOnlyList<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>> batch)
    {
        if (_disposed || !_controller.IsUiAttached || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
        if (string.IsNullOrWhiteSpace(snap.ActiveSessionId)
            || !string.Equals(snap.ActiveSessionId, _freshnessTracker.AcquisitionContext, StringComparison.Ordinal))
        {
            return;
        }

        _observationCounter = (int)Math.Min(int.MaxValue, snap.ObservationCount);
        int previousLiveCount = _truthfulnessTracker.Current.LivePreviewObservationCount;
        SyncLivePreviewCountTo(snap.ObservationCount);
        if (_truthfulnessTracker.Current.LivePreviewObservationCount != previousLiveCount)
        {
            ApplyTruthfulnessSnapshot(_truthfulnessTracker.Refresh());
        }

        bool addedDynamicRow = false;
        MeasurementChannelKey? selectedKey = (SimChannelsList.SelectedItem as ElmMonitorChannelItem)?.ChannelKey;
        bool selectedUpdated = false;

        foreach (KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation> entry in batch)
        {
            MeasurementChannelKey key = entry.Key;
            ElmAcquisitionObservation obs = entry.Value;
            if (!obs.IsDurablyConfirmed)
            {
                _channelCommittedRefs[key] = null;
            }

            ChannelFreshnessSnapshot? channelSnap = _freshnessTracker.GetChannelSnapshot(key);
            if (RouteObservationToChannelItem(key, obs, channelSnap))
            {
                addedDynamicRow = true;
            }

            if (selectedKey is null || key.Equals(selectedKey))
            {
                selectedUpdated = true;
            }
        }

        if (addedDynamicRow)
        {
            ApplyChannelFilter();
            selectedUpdated = true;
        }

        if (selectedUpdated || SimChannelsList.SelectedItem is null)
        {
            UpdateSelectedChannelDisplay();
            DrawRollingChartForSelectedChannel();
        }
        else
        {
            UpdateAgeDisplay();
        }
    }

    private void HandleDtcObservationOnUi(long emittedGeneration, ElmAcquisitionObservation observation)
    {
        if (_disposed || !_controller.IsUiAttached || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (_controller.Generation != emittedGeneration || _uiTerminalGeneration >= emittedGeneration)
        {
            return;
        }

        AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
        _observationCounter = (int)Math.Min(int.MaxValue, snap.ObservationCount);
        int before = _truthfulnessTracker.Current.LivePreviewObservationCount;
        SyncLivePreviewCountTo(snap.ObservationCount);
        if (_truthfulnessTracker.Current.LivePreviewObservationCount != before)
        {
            ApplyTruthfulnessSnapshot(_truthfulnessTracker.Refresh());
        }

        NoteDtcRead(observation);
        foreach (ParsedDiagnosticTroubleCode dtc in observation.Dtcs)
        {
            string label = $"{dtc.DisplayCode} ({dtc.StatusCategory}, ECU {dtc.ReportingEcu ?? "?"})";
            if (!_capturedDtcLabels.Contains(label, StringComparer.Ordinal))
            {
                _capturedDtcLabels.Add(label);
            }
        }

        AcqDtcSummaryText.Text = FormatDtcSummary("none detected so far.");
    }

    private static readonly (string Command, string Name)[] DtcReads = [("03", "stored"), ("07", "pending"), ("0A", "permanent")];

    /// <summary>One failed answer marks that kind of code as not read, even if another module answered.</summary>
    private void NoteDtcRead(ElmAcquisitionObservation observation)
    {
        if (observation.Operation.ExpectedService is 0x03 or 0x07 or 0x0A)
        {
            bool ok = observation.AdapterStatus == ElmResponseStatus.Ok
                && observation.QueryOutcome == DiagnosticQueryOutcome.PositiveResponse;
            string command = observation.Operation.WireCommand;
            _dtcReadSucceeded[command] = ok && _dtcReadSucceeded.GetValueOrDefault(command, true);
        }
    }

    /// <summary>Never says "none" for a kind of code whose answer was missing, refused or damaged.</summary>
    private string FormatDtcSummary(string noneText)
    {
        string[] unread = [.. DtcReads
            .Where(r => _dtcReadSucceeded.TryGetValue(r.Command, out bool ok) && !ok)
            .Select(static r => r.Name)];
        string codes = _capturedDtcLabels.Count > 0
            ? $"Captured DTCs ({_capturedDtcLabels.Count}): {string.Join(", ", _capturedDtcLabels)}"
            : unread.Length > 0 ? "Captured DTCs: result incomplete." : $"Captured DTCs: {noneText}";
        return unread.Length > 0 ? $"{codes} Could not read: {string.Join(", ", unread)} codes." : codes;
    }

    private void ApplyCarWording()
    {
        string title = _liveSourceKind == AcquisitionSourceKind.LiveCar ? "Car values" : "Pretend car values";
        ChannelsTitle.Text = title;
        ChannelFilterLabel.Content = "_Filter values";
        System.Windows.Automation.AutomationProperties.SetName(SimSearch, "Filter values");
        System.Windows.Automation.AutomationProperties.SetName(SimChannelsList, title);
        SelectAllChannelsButton.ToolTip = "Select every value the car reports as supported once connected, or all listed values before connecting.";
        System.Windows.Automation.AutomationProperties.SetName(ConnectSimulatorButton, $"Connect {_sourceNoun}");
        System.Windows.Automation.AutomationProperties.SetName(StartRecordingButton, "Start recording");
        System.Windows.Automation.AutomationProperties.SetName(StopRecordingButton, "Stop recording");
        ConnectSimulatorButton.Content = $"Connect {_sourceNoun}";
        AcqChannelName.Text = _profile.Car!.Name;
        AcqQualityText.Text = "Choose the board, check the steps above, then connect.";
        AcqChartTitle.Text = "Latest 120 readings in this run";
        AcqChartEmpty.Text = $"Connect the {_sourceNoun} and start recording to see values.";
    }

    private void HandleSnapshotOnUi(AcquisitionLifecycleSnapshot snapshot)
    {
        if (_disposed || !_controller.IsUiAttached || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (snapshot.Generation < _controller.Generation)
        {
            return;
        }

        if (_uiTerminalGeneration >= snapshot.Generation && snapshot.State != AcquisitionLifecycleState.Idle)
        {
            return;
        }

        switch (snapshot.State)
        {
            case AcquisitionLifecycleState.Connecting:
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Connecting));
                SetControlsForLifecycleState(AcquisitionLifecycleState.Connecting, ElmAcquisitionState.Connecting);
                break;

            case AcquisitionLifecycleState.Starting:
            case AcquisitionLifecycleState.Recording:
                if (snapshot.ActiveWorkspaceRoot is not null
                    && snapshot.ActiveSessionId is not null
                    && !string.Equals(_truthfulnessTracker.Current.SessionId, snapshot.ActiveSessionId, StringComparison.Ordinal))
                {
                    _truthfulnessTracker.BeginRecording(snapshot.ActiveWorkspaceRoot, snapshot.ActiveSessionId);
                }

                if (snapshot.ActiveSessionId is not null
                    && !string.Equals(_freshnessTracker.AcquisitionContext, snapshot.ActiveSessionId, StringComparison.Ordinal))
                {
                    ResetChannelsForNewSession(snapshot.ActiveSessionId);
                }

                _freshnessTracker.MarkAcquisitionActive();
                if (!_ageRefreshTimer.IsEnabled)
                {
                    _ageRefreshTimer.Start();
                }

                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Recording));
                SetControlsForLifecycleState(snapshot.State, ElmAcquisitionState.Recording);
                break;

            case AcquisitionLifecycleState.Stopping:
            case AcquisitionLifecycleState.Draining:
            case AcquisitionLifecycleState.Finalizing:
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.MarkStopping());
                SetControlsForLifecycleState(snapshot.State, ElmAcquisitionState.Stopping);
                break;

            case AcquisitionLifecycleState.Completed:
                ApplyTerminalSnapshotOnUi(snapshot);
                break;

            case AcquisitionLifecycleState.Faulted:
                if (snapshot.ActiveSessionId is not null)
                {
                    ApplyTerminalSnapshotOnUi(snapshot);
                }
                else
                {
                    _ageRefreshTimer.Stop();
                    _coalesceFlushTimer.Stop();
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                        ElmAcquisitionState.Faulted,
                        errorDetail: snapshot.LastError));
                    AcqQualityText.Text = $"Connection to the {_sourceNoun} failed: {snapshot.LastError}";
                    SetControlsForLifecycleState(AcquisitionLifecycleState.Faulted, ElmAcquisitionState.Faulted);
                }

                break;

            case AcquisitionLifecycleState.Idle:
                _ageRefreshTimer.Stop();
                _coalesceFlushTimer.Stop();
                if (_freshnessTracker.TrackedChannelCount > 0)
                {
                    _freshnessTracker.MarkAcquisitionStopped();
                }

                if (snapshot.IsConnected)
                {
                    ApplyDiscoveryResults(snapshot);
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                        ElmAcquisitionState.Ready,
                        snapshot.AdapterIdentity,
                        snapshot.ProtocolDescription,
                        snapshot.DiscoveredSupportedPids.Count));
                    SetControlsForLifecycleState(AcquisitionLifecycleState.Idle, ElmAcquisitionState.Ready);
                }
                else
                {
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                        snapshot.AdapterState,
                        errorDetail: snapshot.LastError));
                    SetControlsForLifecycleState(AcquisitionLifecycleState.Idle, snapshot.AdapterState);
                }

                UpdateSelectedChannelDisplay();
                DrawRollingChartForSelectedChannel();
                break;
        }
    }

    private void ApplyTerminalSnapshotOnUi(AcquisitionLifecycleSnapshot snapshot)
    {
        if (_uiTerminalGeneration >= snapshot.Generation)
        {
            return;
        }

        _uiTerminalGeneration = snapshot.Generation;
        Interlocked.Increment(ref _coalesceScheduleEpoch);
        _ageRefreshTimer.Stop();
        _coalesceFlushTimer.Stop();
        _uiCoalescer.FlushPending();
        _freshnessTracker.MarkAcquisitionStopped();
        RefreshChannelItemSummariesFromTracker();

        SyncLivePreviewCountTo(snapshot.ObservationCount);
        AcquisitionStatusSnapshot status = _truthfulnessTracker.CompleteRecording(
            snapshot.LastResult,
            snapshot.LastError,
            snapshot.AdapterState);
        ApplyTruthfulnessSnapshot(status);
        SetControlsForLifecycleState(snapshot.State, snapshot.AdapterState);
        UpdateSelectedChannelDisplay();
        DrawRollingChartForSelectedChannel();
    }

    private async Task ObserveRecordingExitAsync(Task? workerTask, long runGeneration, TaskCompletionSource runTcs)
    {
        if (workerTask is not null)
        {
            try
            {
                await workerTask.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Worker cancellation or failure is captured in controller snapshot state.
                _ = ex;
            }
        }

        if (_disposed || !_controller.IsUiAttached || _controller.State == AcquisitionLifecycleState.Disposed || Dispatcher.HasShutdownStarted)
        {
            runTcs.TrySetResult();
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed && _controller.IsUiAttached && _controller.State != AcquisitionLifecycleState.Disposed)
            {
                AcquisitionLifecycleSnapshot current = _controller.GetSnapshot();
                if (current.Generation == runGeneration
                    && current.State is AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted
                    && _uiTerminalGeneration < runGeneration)
                {
                    ApplyTerminalSnapshotOnUi(current);
                }
            }

            runTcs.TrySetResult();
        });
    }

    private void ResyncFromControllerSnapshot(AcquisitionLifecycleSnapshot snapshot)
    {
        if (_disposed || snapshot.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ActiveSessionId))
        {
            _lastSessionId = snapshot.ActiveSessionId;
        }

        if (!string.IsNullOrWhiteSpace(snapshot.ActiveWorkspaceRoot))
        {
            _lastWorkspaceRoot = snapshot.ActiveWorkspaceRoot;
        }

        _observationCounter = (int)Math.Min(int.MaxValue, snapshot.ObservationCount);

        if (snapshot.ActiveSessionId is not null)
        {
            if (!string.Equals(_freshnessTracker.AcquisitionContext, snapshot.ActiveSessionId, StringComparison.Ordinal))
            {
                ResetChannelsForNewSession(snapshot.ActiveSessionId);
            }

            foreach (ElmAcquisitionObservation obs in snapshot.RecentObservations)
            {
                if (obs.Operation.ExpectedService != 0x01)
                {
                    continue;
                }

                var key = MeasurementChannelKey.FromObservation(obs, snapshot.ActiveSessionId);
                ChannelFreshnessSnapshot? existing = _freshnessTracker.GetChannelSnapshot(key);
                bool isNewer = existing is null
                    || obs.ObservedUtc > existing.LastHostReceiptUtc
                    || (obs.ObservedUtc == existing.LastHostReceiptUtc
                        && (existing.LastSourceTicks is null || obs.RelativeTimestampTicks > existing.LastSourceTicks.Value));
                if (isNewer)
                {
                    _freshnessTracker.TryRecordObservation(key, obs, out _, hostReceiptUtcOverride: obs.ObservedUtc);
                }
            }

            bool addedDynamic = false;
            foreach (ChannelFreshnessSnapshot channelSnap in _freshnessTracker.GetAllChannelSnapshots())
            {
                if (RouteSnapshotToChannelItem(channelSnap))
                {
                    addedDynamic = true;
                }
            }

            if (addedDynamic)
            {
                ApplyChannelFilter();
            }

            _capturedDtcLabels.Clear();
            foreach (string label in snapshot.CapturedDtcLabels)
            {
                _capturedDtcLabels.Add(label);
            }

            foreach (ElmAcquisitionObservation obs in snapshot.RecentObservations)
            {
                NoteDtcRead(obs);
            }

            if (_capturedDtcLabels.Count > 0)
            {
                AcqDtcSummaryText.Text = FormatDtcSummary(string.Empty);
            }
            else if (snapshot.IsRecording || snapshot.IsStopInProgress)
            {
                AcqDtcSummaryText.Text = "Captured DTCs: polling stored, pending, and permanent codes...";
            }
            else if (snapshot.State is AcquisitionLifecycleState.Completed or AcquisitionLifecycleState.Faulted)
            {
                AcqDtcSummaryText.Text = FormatDtcSummary("none reported.");
            }
        }

        if (snapshot.IsConnected)
        {
            ApplyDiscoveryResults(snapshot);
        }

        if (snapshot.ActiveWorkspaceRoot is not null && snapshot.ActiveSessionId is not null)
        {
            if (!string.Equals(_truthfulnessTracker.Current.SessionId, snapshot.ActiveSessionId, StringComparison.Ordinal))
            {
                _truthfulnessTracker.BeginRecording(snapshot.ActiveWorkspaceRoot, snapshot.ActiveSessionId);
            }

            SyncLivePreviewCountTo(snapshot.ObservationCount);
        }

        switch (snapshot.State)
        {
            case AcquisitionLifecycleState.Connecting:
                _ageRefreshTimer.Stop();
                if (_freshnessTracker.TrackedChannelCount > 0)
                {
                    _freshnessTracker.MarkAcquisitionStopped();
                }

                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Connecting));
                break;

            case AcquisitionLifecycleState.Starting:
            case AcquisitionLifecycleState.Recording:
                _freshnessTracker.MarkAcquisitionActive();
                _ageRefreshTimer.Start();
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(ElmAcquisitionState.Recording));
                break;

            case AcquisitionLifecycleState.Stopping:
            case AcquisitionLifecycleState.Draining:
            case AcquisitionLifecycleState.Finalizing:
                _freshnessTracker.MarkAcquisitionActive();
                _ageRefreshTimer.Start();
                ApplyTruthfulnessSnapshot(_truthfulnessTracker.MarkStopping());
                break;

            case AcquisitionLifecycleState.Completed:
            case AcquisitionLifecycleState.Faulted:
                _ageRefreshTimer.Stop();
                _coalesceFlushTimer.Stop();
                _freshnessTracker.MarkAcquisitionStopped();
                RefreshChannelItemSummariesFromTracker();
                if (snapshot.ActiveSessionId is not null && _uiTerminalGeneration < snapshot.Generation)
                {
                    _uiTerminalGeneration = snapshot.Generation;
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.CompleteRecording(
                        snapshot.LastResult,
                        snapshot.LastError,
                        snapshot.AdapterState));
                }
                else if (snapshot.State == AcquisitionLifecycleState.Faulted && snapshot.ActiveSessionId is null)
                {
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                        ElmAcquisitionState.Faulted,
                        errorDetail: snapshot.LastError));
                }
                else
                {
                    ApplyTruthfulnessSnapshot(_truthfulnessTracker.Refresh());
                }

                break;

            case AcquisitionLifecycleState.Idle:
                _ageRefreshTimer.Stop();
                if (_freshnessTracker.TrackedChannelCount > 0)
                {
                    _freshnessTracker.MarkAcquisitionStopped();
                }

                ApplyTruthfulnessSnapshot(_truthfulnessTracker.SetConnectionState(
                    snapshot.AdapterState,
                    snapshot.AdapterIdentity,
                    snapshot.ProtocolDescription,
                    snapshot.DiscoveredSupportedPids.Count,
                    snapshot.LastError));
                break;
        }

        SetControlsForLifecycleState(snapshot.State, snapshot.AdapterState);
        UpdateSelectedChannelDisplay();
        DrawRollingChartForSelectedChannel();
    }

    private void SyncLivePreviewCountTo(long targetCount)
    {
        long cappedTarget = Math.Min(int.MaxValue, Math.Max(0L, targetCount));
        while (!_truthfulnessTracker.Current.IsTerminal
               && _truthfulnessTracker.Current.LivePreviewObservationCount < cappedTarget)
        {
            _truthfulnessTracker.RecordLivePreview();
        }
    }

    private void TriggerFireAndForgetShutdown()
    {
        Task<AcquisitionShutdownOutcome> shutdownTask = _controller.ShutdownAsync(
            AcquisitionLifecycleController.DefaultShutdownTimeout);
        if (!shutdownTask.IsCompleted)
        {
            _ = shutdownTask.ContinueWith(
                static t => _ = t.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private void InitializeDefaultChannels()
    {
        var defaultPoll = new HashSet<string>(StringComparer.Ordinal)
        {
            "010C",
            "0105",
            "010D",
            "0106",
            "0110",
            "0142",
        };

        foreach (ElmApprovedOperation op in ElmOperationPolicy.PolledMeasurementOperations)
        {
            if (op.ExpectedParameterId is not byte pid || pid <= 0x03)
            {
                continue;
            }

            string signalId = ObdPidCatalog.All.FirstOrDefault(p => p.ParameterId == pid)?.SignalId ?? op.OperationId;
            _allChannels.Add(new ElmMonitorChannelItem
            {
                Operation = op,
                SignalId = signalId,
                DisplayName = op.DisplayName,
                ParameterId = pid,
                IsSelectedForPolling = defaultPoll.Contains(op.WireCommand),
                DiscoveryLabel = "Not connected",
            });
        }

        ElmMonitorChannelItem[] ordered = _allChannels
            .OrderByDescending(static c => c.Operation.WireCommand == "010C")
            .ThenByDescending(static c => c.IsSelectedForPolling)
            .ToArray();
        _allChannels.Clear();
        foreach (ElmMonitorChannelItem item in ordered)
        {
            _allChannels.Add(item);
        }

        ApplyChannelFilter();
        UpdateChannelSelectionSummary();
    }

    private CancellationToken ResetPendingSessionWork()
    {
        Interlocked.Increment(ref _uiSessionGeneration);
        Interlocked.Increment(ref _coalesceScheduleEpoch);
        _coalesceFlushTimer.Stop();
        Volatile.Write(ref _scheduledCoalesceCallback, null);
        _uiCoalescer.Reset();

        CancellationTokenSource? prior = _sessionSwitchCts;
        _sessionSwitchCts = new CancellationTokenSource();
        if (prior is not null)
        {
            try
            {
                prior.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            prior.Dispose();
        }

        return _sessionSwitchCts.Token;
    }

    private void CancelPendingSessionWork()
    {
        Interlocked.Increment(ref _uiSessionGeneration);
        Interlocked.Increment(ref _coalesceScheduleEpoch);
        _coalesceFlushTimer.Stop();
        Volatile.Write(ref _scheduledCoalesceCallback, null);
        _uiCoalescer.Reset();

        CancellationTokenSource? prior = Interlocked.Exchange(ref _sessionSwitchCts, null);
        if (prior is not null)
        {
            try
            {
                prior.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            prior.Dispose();
        }
    }

    private void ResetChannelsForNewSession(string sessionId, AcquisitionSourceKind? sourceKind = null)
    {
        _ = ResetPendingSessionWork();
        _activeSourceKind = sourceKind ?? _liveSourceKind;
        _freshnessTracker.ResetForNewSession(sessionId, clearSelection: true);
        _capabilityTracker.Reset();
        _channelCommittedRefs.Clear();
        _channelTimings.Clear();

        _allChannels.RemoveAll(static c => c.IsDynamicResponderEntry);
        foreach (ElmMonitorChannelItem item in _allChannels)
        {
            item.ChannelKey = null;
            item.SourceEcu = "(pending)";
            item.LatestValueSummary = "(awaiting reply)";
        }

        AcqAppendRefText.Text = "Append ref: Provisional (no committed append ref)";
        AcqTimingText.Text = "Timing: Unavailable";
        InspectChannelEvidenceButton.IsEnabled = false;
        ApplyChannelFilter();
        UpdateChannelSelectionSummary();
    }

    private bool RouteObservationToChannelItem(
        MeasurementChannelKey key,
        ElmAcquisitionObservation obs,
        ChannelFreshnessSnapshot? channelSnap)
    {
        string summary = channelSnap?.ValueDisplayText ?? FormatSummaryFallback(obs);
        return AssignChannelItem(key, obs.Operation, key.ResponderEcu, summary);
    }

    private bool RouteSnapshotToChannelItem(ChannelFreshnessSnapshot channelSnap)
    {
        ElmMonitorChannelItem? existing = _allChannels.FirstOrDefault(c => channelSnap.Key.Equals(c.ChannelKey));
        if (existing is not null)
        {
            existing.SourceEcu = channelSnap.ResponderEcu;
            existing.LatestValueSummary = channelSnap.ValueDisplayText;
            return false;
        }

        ElmMonitorChannelItem? baseMatch = _allChannels.FirstOrDefault(
            c => !c.IsDynamicResponderEntry
                 && string.Equals(c.Operation.OperationId, channelSnap.Key.OperationId, StringComparison.Ordinal));
        if (baseMatch is null)
        {
            return false;
        }

        return AssignChannelItem(channelSnap.Key, baseMatch.Operation, channelSnap.ResponderEcu, channelSnap.ValueDisplayText);
    }

    private bool AssignChannelItem(
        MeasurementChannelKey key,
        ElmApprovedOperation operation,
        string responderEcu,
        string valueSummary)
    {
        ElmMonitorChannelItem? exact = _allChannels.FirstOrDefault(c => key.Equals(c.ChannelKey));
        if (exact is not null)
        {
            exact.SourceEcu = responderEcu;
            exact.LatestValueSummary = valueSummary;
            return false;
        }

        int baseIndex = _allChannels.FindIndex(
            c => !c.IsDynamicResponderEntry
                 && string.Equals(c.Operation.OperationId, key.OperationId, StringComparison.Ordinal));
        if (baseIndex < 0)
        {
            return false;
        }

        ElmMonitorChannelItem baseItem = _allChannels[baseIndex];
        if (baseItem.ChannelKey is null)
        {
            baseItem.ChannelKey = key;
            baseItem.SourceEcu = responderEcu;
            baseItem.LatestValueSummary = valueSummary;
            if (key.Service is byte svc && key.ParameterId is byte pid)
            {
                CapabilityEvidenceState capState = _capabilityTracker.GetResponderState(svc, pid, key.Responder);
                baseItem.DiscoveryLabel = capState != CapabilityEvidenceState.Unknown
                    ? FormatCapabilityDiscoveryLabel(new ChannelCapability(key.Responder, svc, pid, capState, 0, 0), pid)
                    : $"Responder ECU {responderEcu} (live)";
            }

            return false;
        }

        int insertIndex = baseIndex + 1;
        while (insertIndex < _allChannels.Count
               && _allChannels[insertIndex].IsDynamicResponderEntry
               && string.Equals(_allChannels[insertIndex].Operation.OperationId, key.OperationId, StringComparison.Ordinal))
        {
            insertIndex++;
        }

        var responderItem = new ElmMonitorChannelItem
        {
            Operation = operation,
            SignalId = key.SignalId,
            DisplayName = $"{operation.DisplayName} [{responderEcu}]",
            ParameterId = operation.ExpectedParameterId ?? baseItem.ParameterId,
            IsSelectedForPolling = baseItem.IsSelectedForPolling,
            CanModifySelection = baseItem.CanModifySelection,
            DiscoveryLabel = $"Responder ECU {responderEcu} (live)",
            SourceEcu = responderEcu,
            LatestValueSummary = valueSummary,
            IsDynamicResponderEntry = true,
            ChannelKey = key,
        };

        _allChannels.Insert(insertIndex, responderItem);
        return true;
    }

    private void RefreshChannelItemSummariesFromTracker()
    {
        foreach (ElmMonitorChannelItem item in _allChannels)
        {
            if (item.ChannelKey is not null)
            {
                ChannelFreshnessSnapshot? snap = _freshnessTracker.GetChannelSnapshot(item.ChannelKey);
                if (snap is not null)
                {
                    item.SourceEcu = snap.ResponderEcu;
                    item.LatestValueSummary = snap.ValueDisplayText;
                }
            }
        }
    }

    private static string FormatSummaryFallback(ElmAcquisitionObservation obs) =>
        obs.Measurement is { Validity: Core.Quality.SampleValidity.Valid, Value: { IsInitialized: true } fp }
            ? $"{DiagnosticSensorCatalogBuilder.FormatFixedPoint(fp)} {obs.Measurement.Unit}"
            : $"{obs.QueryOutcome} ({obs.AdapterStatus})";

    private void ApplyDiscoveryResults(AcquisitionLifecycleSnapshot snapshot)
    {
        _capabilityTracker.IngestDiscoveryObservations(snapshot.DiscoveryObservations);
        string activeContext = string.IsNullOrWhiteSpace(snapshot.ActiveSessionId)
            ? _freshnessTracker.AcquisitionContext
            : snapshot.ActiveSessionId;

        bool addedDynamic = false;
        foreach (ElmMonitorChannelItem ch in _allChannels.ToArray())
        {
            if (ch.IsDynamicResponderEntry)
            {
                continue;
            }

            ParameterCapabilityView capView = _capabilityTracker.GetView(0x01, ch.ParameterId);
            if (capView.PerResponder.Length > 0)
            {
                ChannelCapability primary = capView.PerResponder[0];
                ch.DiscoveryLabel = FormatCapabilityDiscoveryLabel(primary, ch.ParameterId);
                if (ch.ChannelKey is null)
                {
                    ch.SourceEcu = primary.Responder.Value;
                }

                for (int i = 1; i < capView.PerResponder.Length; i++)
                {
                    ChannelCapability extra = capView.PerResponder[i];
                    var extraKey = MeasurementChannelKey.FromOperation(ch.Operation, extra.Responder.Value, activeContext);
                    if (_allChannels.Any(c => extraKey.Equals(c.ChannelKey)))
                    {
                        continue;
                    }

                    int insertIndex = _allChannels.IndexOf(ch) + 1;
                    while (insertIndex < _allChannels.Count
                           && _allChannels[insertIndex].IsDynamicResponderEntry
                           && string.Equals(_allChannels[insertIndex].Operation.OperationId, ch.Operation.OperationId, StringComparison.Ordinal))
                    {
                        insertIndex++;
                    }

                    _allChannels.Insert(insertIndex, new ElmMonitorChannelItem
                    {
                        Operation = ch.Operation,
                        SignalId = extraKey.SignalId,
                        DisplayName = $"{ch.Operation.DisplayName} [{extra.Responder.Value}]",
                        ParameterId = ch.ParameterId,
                        IsSelectedForPolling = ch.IsSelectedForPolling,
                        CanModifySelection = false,
                        DiscoveryLabel = FormatCapabilityDiscoveryLabel(extra, ch.ParameterId),
                        SourceEcu = extra.Responder.Value,
                        LatestValueSummary = "(awaiting reply)",
                        IsDynamicResponderEntry = true,
                        ChannelKey = extraKey,
                    });
                    addedDynamic = true;
                }
            }
            else
            {
                bool supported = snapshot.DiscoveredSupportedPids.Contains(ch.ParameterId);
                ch.DiscoveryLabel = supported
                    ? $"Supported (discovered 0x{ch.ParameterId:X2})"
                    : $"Unreported in discovery bitmaps (0x{ch.ParameterId:X2})";
                if (ch.ChannelKey is null)
                {
                    ch.SourceEcu = "(discovered)";
                }
            }
        }

        if (addedDynamic)
        {
            ApplyChannelFilter();
        }

        UpdateChannelSelectionSummary(snapshot);
    }

    private static string FormatCapabilityDiscoveryLabel(ChannelCapability cap, byte parameterId) =>
        cap.State switch
        {
            CapabilityEvidenceState.DeclaredSupported => $"Supported ({cap.Responder.Value}, 0x{parameterId:X2})",
            CapabilityEvidenceState.DeclaredUnsupported => $"DeclaredUnsupported ({cap.Responder.Value}, 0x{parameterId:X2})",
            CapabilityEvidenceState.Conflict => $"Conflict ({cap.Responder.Value}, 0x{parameterId:X2})",
            CapabilityEvidenceState.Observed => $"Observed ({cap.Responder.Value}, 0x{parameterId:X2})",
            CapabilityEvidenceState.Failed => $"Failed ({cap.Responder.Value}, 0x{parameterId:X2})",
            _ => $"Unreported ({cap.Responder.Value}, 0x{parameterId:X2})",
        };

    private void ApplyChannelFilter()
    {
        string term = SimSearch.Text.Trim();
        ElmMonitorChannelItem[] filtered = _allChannels
            .Where(c => string.IsNullOrEmpty(term)
                || c.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.SignalId.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.Operation.WireCommand.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.SourceEcu.Contains(term, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        ElmMonitorChannelItem? current = SimChannelsList.SelectedItem as ElmMonitorChannelItem;
        SimChannelsList.ItemsSource = filtered;
        if (filtered.Length > 0)
        {
            ElmMonitorChannelItem target = current is not null && Array.IndexOf(filtered, current) >= 0
                ? current
                : filtered.FirstOrDefault(static c => c.IsSelectedForPolling) ?? filtered[0];
            SimChannelsList.SelectedItem = target;
            _freshnessTracker.SetSelectedChannel(target.ChannelKey);
        }
        else
        {
            SimChannelsList.SelectedItem = null;
            _freshnessTracker.ClearSelection();
            UpdateSelectedChannelDisplay();
            DrawRollingChartForSelectedChannel();
        }

        SimChannelSummary.Text = $"{filtered.Length} of {_allChannels.Count} channel(s)";
    }

    private void UpdateSelectedChannelDisplay()
    {
        if (SimChannelsList.SelectedItem is not ElmMonitorChannelItem ch)
        {
            AcqChannelName.Text = "No channel selected";
            AcqReading.Text = "No matching channel";
            AcqQualityText.Text = "No channel matches the current filter or selection.";
            AcqAppendRefText.Text = "Append ref: Provisional (no committed append ref)";
            AcqTimingText.Text = "Timing: Unavailable";
            AcqProvenanceText.Text = _activeSourceKind == AcquisitionSourceKind.OfflineReplay
                ? "OFFLINE REPLAY (Committed SQLite) • Read-only session replay."
                : _truthfulnessTracker.Current.SourceBannerText;
            InspectChannelEvidenceButton.IsEnabled = false;
            InspectChannelEvidenceButton.ToolTip = "Disabled: no channel selected.";
            UpdateAgeDisplay();
            return;
        }

        AcquisitionLifecycleSnapshot lifecycleSnap = _controller.GetSnapshot();
        AcqChannelName.Text = $"{ch.Operation.DisplayName}   /   {ch.SourceEcu}";

        DiagnosticEvidenceReference? committedRef = ch.ChannelKey is not null
            && _channelCommittedRefs.TryGetValue(ch.ChannelKey, out DiagnosticEvidenceReference? foundRef)
            ? foundRef
            : null;
        if (committedRef is { IsPersisted: true, AppendIndex: long appendIdx })
        {
            AcqAppendRefText.Text = $"Append ref: Committed (append #{appendIdx})";
            InspectChannelEvidenceButton.IsEnabled = true;
            InspectChannelEvidenceButton.ToolTip = $"Open committed evidence at append #{appendIdx}.";
        }
        else
        {
            AcqAppendRefText.Text = "Append ref: Provisional (no committed append ref)";
            InspectChannelEvidenceButton.IsEnabled = false;
            InspectChannelEvidenceButton.ToolTip = "Disabled: no committed append reference exists (Provisional).";
        }

        ElmExchangeTiming? timing = ch.ChannelKey is not null
            && _channelTimings.TryGetValue(ch.ChannelKey, out ElmExchangeTiming? foundTiming)
            ? foundTiming
            : null;
        AcqTimingText.Text = timing is ElmExchangeTiming exTiming
            ? string.Create(CultureInfo.InvariantCulture, $"Timing: t4={exTiming.ReplyCompleteElapsed.TotalMilliseconds:0.0} ms (±{exTiming.HalfWidth.TotalMilliseconds:0.0} ms)")
            : "Timing: Unavailable";

        ChannelFreshnessSnapshot? channelSnap = ch.ChannelKey is not null
            ? _freshnessTracker.GetChannelSnapshot(ch.ChannelKey)
            : null;
        if (channelSnap is null || !channelSnap.IsSampled)
        {
            bool awaitingReply = IsRecording || _truthfulnessTracker.Current.PersistenceState == AcquisitionPersistenceState.PreviewOnlyPending;
            AcqReading.Text = awaitingReply ? "Waiting for reply..." : "Not sampled";
            AcqQualityText.Text = $"Selected channel: {ch.DiscoveryLabel}";
            AcqProvenanceText.Text = _activeSourceKind == AcquisitionSourceKind.OfflineReplay
                ? "OFFLINE REPLAY (Committed SQLite) • Read-only session replay."
                : _truthfulnessTracker.Current.SourceBannerText;
            UpdateAgeDisplay();
            return;
        }

        CapabilityEvidenceState capState = ch.ChannelKey?.Service is byte svc && ch.ChannelKey.ParameterId is byte pid
            ? _capabilityTracker.GetResponderState(svc, pid, ch.ChannelKey.Responder)
            : CapabilityEvidenceState.Unknown;

        string statusLabel = ChannelFreshnessSnapshot.FormatQualityStatus(
            channelSnap.LatestAdapterStatus ?? ElmResponseStatus.Ok,
            channelSnap.LatestQueryOutcome ?? DiagnosticQueryOutcome.PositiveResponse,
            channelSnap.LatestAvailability,
            capState);
        string conflictSuffix = capState == CapabilityEvidenceState.Conflict && !channelSnap.QualityDisplayText.Contains("Conflict", StringComparison.Ordinal)
            ? " · Conflict"
            : string.Empty;

        AcqReading.Text = channelSnap.ValueDisplayText;
        AcqQualityText.Text = _activeSourceKind == AcquisitionSourceKind.OfflineReplay
            ? $"Replayed measurement ({statusLabel}): {channelSnap.QualityDisplayText}{conflictSuffix}"
            : $"Selected measurement (Provisional live preview; status={statusLabel}): {channelSnap.QualityDisplayText}{conflictSuffix}";
        AcqProvenanceText.Text = _activeSourceKind == AcquisitionSourceKind.OfflineReplay
            ? $"REPLAY (Committed SQLite)   /   ECU {channelSnap.ResponderEcu}   /   Cmd {channelSnap.WireCommand}"
            : $"{LiveLabel}   /   ECU {channelSnap.ResponderEcu}   /   Cmd {channelSnap.WireCommand}   ·   Protocol {lifecycleSnap.ProtocolDescription}{MeasuredRateText()}";
        UpdateAgeDisplay();
    }

    private string MeasuredRateText() => _readingRate.PerSecond is { } rate
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"   ·   {rate:0.0} readings/s measured") + _focusText
        : string.Empty;

    private string LiveLabel => _liveSourceKind switch
    {
        AcquisitionSourceKind.LiveCar => "REAL CAR (unverified)",
        AcquisitionSourceKind.BenchPretendCar => "DESK PRETEND CAR",
        _ => "SIMULATOR (SyntheticDeclared)",
    };

    private void UpdateTile()
    {
        ElmMonitorChannelItem? channel = SimChannelsList.SelectedItem as ElmMonitorChannelItem;
        Tile.Reading = ReadingFor(
            channel?.Operation.DisplayName ?? "No channel selected",
            channel?.ChannelKey is { } key ? _freshnessTracker.GetChannelSnapshot(key) : null);
        // The status line explains an empty tile: waiting, not sampled, timed out and so on.
        AcqReading.Visibility = Tile.Reading.FormattedValue is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>A live channel as the tile may show it. A value that has aged is Stale and carries its age.</summary>
    internal static InstrumentReadingModel ReadingFor(string label, ChannelFreshnessSnapshot? snapshot)
    {
        if (snapshot is not { IsSampled: true })
        {
            return new(InstrumentVisualState.Missing, label);
        }

        bool partial = snapshot.LatestAdapterStatus == ElmResponseStatus.PartialWithAdapterError;
        if ((snapshot.LatestValidity == SampleValidity.Valid || partial) && snapshot.LatestValue is { IsInitialized: true } value)
        {
            return new(
                snapshot.IsStale ? InstrumentVisualState.Stale : InstrumentVisualState.Valid,
                partial ? label + " (partial)" : label,
                DiagnosticSensorCatalogBuilder.FormatFixedPoint(value),
                snapshot.Unit,
                snapshot.IsStale ? snapshot.Age ?? TimeSpan.Zero : null);
        }

        InstrumentVisualState state =
            snapshot.LatestAvailability == CapabilityAvailability.Unsupported || snapshot.LatestQueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation
                ? InstrumentVisualState.Unsupported
                : snapshot.LatestValidity == SampleValidity.Timeout || snapshot.LatestQueryOutcome == DiagnosticQueryOutcome.Timeout
                    ? InstrumentVisualState.Timeout
                    : snapshot.LatestValidity == SampleValidity.Missing || snapshot.LatestQueryOutcome == DiagnosticQueryOutcome.NoResponse
                        ? InstrumentVisualState.Missing
                        : InstrumentVisualState.Error;
        return new(state, label);
    }

    private void UpdateAgeDisplay()
    {
        UpdateTile();
        ShowCockpit();
        if (SimChannelsList.SelectedItem is ElmMonitorChannelItem ch && ch.ChannelKey is not null)
        {
            ChannelFreshnessSnapshot? snap = _freshnessTracker.GetChannelSnapshot(ch.ChannelKey);
            AcqAgeText.Text = snap is not null ? snap.AgeDisplayText : "Age: -";
        }
        else
        {
            AcqAgeText.Text = "Age: -";
        }

        TimeSpan? globalHeartbeat = _freshnessTracker.GetGlobalHeartbeatAge();
        AcqHeartbeatText.Text = globalHeartbeat is TimeSpan hb
            ? string.Create(CultureInfo.InvariantCulture, $"Stream heartbeat: {hb.TotalSeconds:0.0} s")
            : "Stream heartbeat: -";
    }

    private void DrawRollingChartForSelectedChannel()
    {
        SignalChartRenderer.Clear(AcqChart);
        if (SimChannelsList.SelectedItem is not ElmMonitorChannelItem ch)
        {
            AcqChartTitle.Text = "Latest readings (no channel selected)";
            AcqChartEmpty.Text = "Select a sensor channel or adjust the search filter.";
            AcqChartEmpty.Visibility = Visibility.Visible;
            return;
        }

        if (ch.ChannelKey is null)
        {
            bool awaitingReply = IsRecording || _truthfulnessTracker.Current.PersistenceState == AcquisitionPersistenceState.PreviewOnlyPending;
            AcqChartTitle.Text = $"{ch.Operation.DisplayName} ({ch.SourceEcu}) • Rolling window (0 pts)";
            AcqChartEmpty.Text = awaitingReply
                ? $"Waiting for live samples on {ch.Operation.DisplayName}..."
                : $"Connect the {_sourceNoun} and start recording to see values.";
            AcqChartEmpty.Visibility = Visibility.Visible;
            return;
        }

        SignalChartProjection projection = LiveChannelChartBuilder.Build(
            _freshnessTracker,
            ch.ChannelKey,
            ch.Operation.DisplayName);
        SignalChartRenderer.Show(AcqChart, AcqChartTitle, AcqChartEmpty, projection);
    }

    private void ApplyTruthfulnessSnapshot(AcquisitionStatusSnapshot snapshot)
    {
        AcqStateText.Text = snapshot.LifecycleBannerText;
        // A capture that did not end well must not be folded out of sight.
        if (snapshot.PersistenceState is AcquisitionPersistenceState.SessionConfirmedIncomplete or AcquisitionPersistenceState.UnconfirmedOrFaulted)
        {
            CaptureMetadata.IsExpanded = true;
        }

        AcqFinalizationText.Text = snapshot.FinalizationBannerText;
        AcqPersistenceText.Text = snapshot.PersistenceBannerText;
        if (_freshnessTracker.TrackedChannelCount == 0)
        {
            AcqProvenanceText.Text = snapshot.SourceBannerText;
        }

        string statusKey = snapshot.PersistenceState switch
        {
            AcquisitionPersistenceState.SessionConfirmedComplete => "Good",
            AcquisitionPersistenceState.PreviewOnlyPending or AcquisitionPersistenceState.SessionConfirmedIncomplete => "Caution",
            AcquisitionPersistenceState.UnconfirmedOrFaulted => "Fault",
            _ => "Muted",
        };
        AcqFinalizationText.SetResourceReference(TextBlock.ForegroundProperty, statusKey);
        AcqPersistenceText.SetResourceReference(TextBlock.ForegroundProperty, statusKey);

        OpenSessionButton.IsEnabled = snapshot.Navigation.CanOpenSession;
        InspectCapturedEvidenceButton.IsEnabled = snapshot.Navigation.CanInspectEvidence;
        ViewCapturedFaultsButton.IsEnabled = snapshot.Navigation.CanViewFaults;

        OpenSessionButton.ToolTip = snapshot.Navigation.Reason;
        InspectCapturedEvidenceButton.ToolTip = snapshot.Navigation.Reason;
        ViewCapturedFaultsButton.ToolTip = snapshot.Navigation.Reason;

        StatusChanged?.Invoke(snapshot);
    }

    private void SetControlsForLifecycleState(AcquisitionLifecycleState lifecycleState, ElmAcquisitionState adapterState)
    {
        ElmAcquisitionState effectiveState = lifecycleState switch
        {
            AcquisitionLifecycleState.Connecting => ElmAcquisitionState.Connecting,
            AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording => ElmAcquisitionState.Recording,
            AcquisitionLifecycleState.Stopping or AcquisitionLifecycleState.Draining or AcquisitionLifecycleState.Finalizing => ElmAcquisitionState.Stopping,
            _ => adapterState,
        };

        AcqStateText.Text = $"State: {effectiveState}";
        bool isConnected = effectiveState is ElmAcquisitionState.Ready or ElmAcquisitionState.Recording or ElmAcquisitionState.Stopping;
        ConnectSimulatorButton.Content = isConnected ? "Disconnect" : $"Connect {_sourceNoun}";
        ConnectSimulatorButton.IsEnabled = effectiveState is ElmAcquisitionState.Disconnected or ElmAcquisitionState.Faulted or ElmAcquisitionState.Ready;
        StartRecordingButton.IsEnabled = effectiveState == ElmAcquisitionState.Ready;
        StopRecordingButton.IsEnabled = lifecycleState is AcquisitionLifecycleState.Starting or AcquisitionLifecycleState.Recording;
        MarkEventButton.IsEnabled = StopRecordingButton.IsEnabled;

        bool canSelect = effectiveState is ElmAcquisitionState.Disconnected or ElmAcquisitionState.Faulted or ElmAcquisitionState.Ready;
        SelectAllChannelsButton.IsEnabled = canSelect;
        ClearChannelsButton.IsEnabled = canSelect;
        foreach (ElmMonitorChannelItem ch in _allChannels)
        {
            ch.CanModifySelection = canSelect && !ch.IsDynamicResponderEntry;
        }
    }

    /// <summary>
    /// Selects every visible selectable sensor. On a connected car/bench reader with discovered support bitmaps,
    /// selects only the sensors the vehicle declared supported (leaving unsupported ones unticked).
    /// </summary>
    internal void SelectAllChannels()
    {
        if (_disposed || !SelectAllChannelsButton.IsEnabled)
        {
            return;
        }

        AcquisitionLifecycleSnapshot snap = _controller.GetSnapshot();
        bool restrictToSupported = _profile.IsCarReader && snap.IsConnected && snap.DiscoveredSupportedPids.Count > 0;
        foreach (ElmMonitorChannelItem ch in VisibleSelectableChannels())
        {
            ch.IsSelectedForPolling = !restrictToSupported || snap.DiscoveredSupportedPids.Contains(ch.ParameterId);
        }

        UpdateChannelSelectionSummary(snap);
    }

    /// <summary>Unchecks every visible selectable sensor.</summary>
    internal void ClearChannelSelection()
    {
        if (_disposed || !ClearChannelsButton.IsEnabled)
        {
            return;
        }

        foreach (ElmMonitorChannelItem ch in VisibleSelectableChannels())
        {
            ch.IsSelectedForPolling = false;
        }

        UpdateChannelSelectionSummary();
    }

    private IEnumerable<ElmMonitorChannelItem> VisibleSelectableChannels()
    {
        IEnumerable<ElmMonitorChannelItem> visible = SimChannelsList.ItemsSource as IEnumerable<ElmMonitorChannelItem> ?? _allChannels;
        return visible.Where(static c => !c.IsDynamicResponderEntry && c.CanModifySelection);
    }

    private void UpdateChannelSelectionSummary(AcquisitionLifecycleSnapshot? snapshot = null)
    {
        AcquisitionLifecycleSnapshot snap = snapshot ?? _controller.GetSnapshot();
        int selected = _allChannels.Count(static c => !c.IsDynamicResponderEntry && c.IsSelectedForPolling);
        int supported = snap.DiscoveredSupportedPids?.Count ?? 0;
        SimChannelSummary.Text = supported > 0
            ? $"{selected} selected · {_allChannels.Count} channel(s) · {supported} supported bit(s) reported"
            : $"{selected} selected · {_allChannels.Count} channel(s)";
    }

    private void SelectAllChannelsButton_Click(object sender, RoutedEventArgs e) => SelectAllChannels();

    private void ClearChannelsButton_Click(object sender, RoutedEventArgs e) => ClearChannelSelection();

    private void PollCheck_Click(object sender, RoutedEventArgs e) => UpdateChannelSelectionSummary();

    private void SimSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyChannelFilter();

    private void SimChannelsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ElmMonitorChannelItem? item = SimChannelsList.SelectedItem as ElmMonitorChannelItem;
        _freshnessTracker.SetSelectedChannel(item?.ChannelKey);
        UpdateSelectedChannelDisplay();
        DrawRollingChartForSelectedChannel();
    }



    private async void ConnectSimulatorButton_Click(object sender, RoutedEventArgs e) =>
        await ConnectSimulatorAsync().ConfigureAwait(true);

    private async void StartRecordingButton_Click(object sender, RoutedEventArgs e) =>
        await StartRecordingAsync().ConfigureAwait(true);

    private async void StopRecordingButton_Click(object sender, RoutedEventArgs e) =>
        await StopRecordingAsync().ConfigureAwait(true);

    private void OpenSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastWorkspaceRoot) && !string.IsNullOrWhiteSpace(_lastSessionId))
        {
            OpenCapturedSession?.Invoke(_lastWorkspaceRoot, _lastSessionId);
        }
    }

    private void InspectCapturedEvidenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastWorkspaceRoot) && !string.IsNullOrWhiteSpace(_lastSessionId))
        {
            InspectCapturedEvidence?.Invoke(_lastWorkspaceRoot, _lastSessionId);
        }
    }

    private void InspectChannelEvidenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SimChannelsList.SelectedItem is not ElmMonitorChannelItem ch || ch.ChannelKey is null)
        {
            return;
        }

        if (!_channelCommittedRefs.TryGetValue(ch.ChannelKey, out DiagnosticEvidenceReference? committedRef)
            || committedRef is not { IsPersisted: true, AppendIndex: long appendIdx }
            || string.IsNullOrWhiteSpace(committedRef.SessionId))
        {
            return;
        }

        string workspaceRoot = _lastWorkspaceRoot ?? _activeWorkspace ?? string.Empty;
        if (InspectChannelEvidence is not null)
        {
            InspectChannelEvidence.Invoke(workspaceRoot, committedRef.SessionId, appendIdx);
        }
        else if (!string.IsNullOrWhiteSpace(workspaceRoot))
        {
            InspectCapturedEvidence?.Invoke(workspaceRoot, committedRef.SessionId);
        }
    }

    /// <summary>
    /// Loads a committed SQLite session in offline <see cref="AcquisitionSourceKind.OfflineReplay"/> mode.
    /// Cancels any prior pending session work, binds per-responder keys with real committed append references,
    /// and displays <c>Unavailable</c> for timing metadata absent from v1 records (never <c>0</c>).
    /// </summary>
    public async Task LoadReplaySessionAsync(
        string workspaceRoot,
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
        {
            return;
        }

        if (_controller.IsRecording || _controller.GetSnapshot().IsConnected || IsLifecycleActive)
        {
            await DisconnectSimulatorAsync().ConfigureAwait(true);
            if (_disposed || _controller.State == AcquisitionLifecycleState.Disposed)
            {
                return;
            }
        }

        ResetChannelsForNewSession(sessionId, AcquisitionSourceKind.OfflineReplay);
        long expectedGen = Volatile.Read(ref _uiSessionGeneration);
        CancellationToken sessionToken = _sessionSwitchCts?.Token ?? CancellationToken.None;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, sessionToken);

        _lastWorkspaceRoot = workspaceRoot;
        _lastSessionId = sessionId;

        DiagnosticInvestigationReport report;
        try
        {
            ISessionReader store = SessionStoreFactory?.Invoke(workspaceRoot) as ISessionReader
                ?? new SqliteSessionStore(workspaceRoot);
            ICommittedEvidenceReader reader = await store
                .OpenTerminalSnapshotAsync(sessionId, readBatchSize: 256, cancellationToken: linkedCts.Token)
                .ConfigureAwait(true);
            try
            {
                report = await DiagnosticSessionReplay
                    .InvestigateSessionAsync(
                        reader,
                        vehicleProfile: null,
                        manualDtcs: null,
                        vehicleDefinition: null,
                        sampleWindow: null,
                        includePartialAdapterErrors: true,
                        cancellationToken: linkedCts.Token)
                    .ConfigureAwait(true);
            }
            finally
            {
                await reader.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (_disposed || expectedGen != Volatile.Read(ref _uiSessionGeneration) || linkedCts.IsCancellationRequested)
        {
            return;
        }

        var measurementByAppend = new Dictionary<long, DecodedDiagnosticMeasurement>();
        foreach (DecodedDiagnosticMeasurement measurement in report.DecodedMeasurements)
        {
            if (measurement.EvidenceReference?.AppendIndex is { } index)
            {
                measurementByAppend.TryAdd(index, measurement);
            }
        }

        foreach (DiagnosticResponseEnvelope env in report.ObservedRawResponses)
        {
            if (env.ServiceId != 0x01 || env.ExpectedParameterId is not byte pid)
            {
                continue;
            }

            ElmApprovedOperation? op = ElmOperationPolicy.PolledMeasurementOperations
                .FirstOrDefault(o => o.ExpectedService == 0x01 && o.ExpectedParameterId == pid);
            if (op is null)
            {
                continue;
            }

            ElmResponseStatus adapterStatus = env.Note?.Contains("PartialWithAdapterError", StringComparison.Ordinal) == true
                ? ElmResponseStatus.PartialWithAdapterError
                : ElmResponseStatus.Ok;

            long? appendIdx = env.EvidenceReference?.AppendIndex;
            DecodedDiagnosticMeasurement? matchedMeasurement = appendIdx.HasValue
                ? measurementByAppend.GetValueOrDefault(appendIdx.Value)
                : null;
            DiagnosticQueryOutcome queryOutcome = matchedMeasurement switch
            {
                { Availability: Core.Quality.CapabilityAvailability.Unsupported } => DiagnosticQueryOutcome.UnsupportedOperation,
                { QueryOutcome: var outcome } => outcome,
                _ => DiagnosticQueryOutcome.MalformedResponse,
            };

            var obs = new ElmAcquisitionObservation(
                op,
                DateTimeOffset.UnixEpoch,
                env.EvidenceReference?.TimestampTicks ?? 0L,
                env.SourceEcu,
                matchedMeasurement,
                Dtcs: [],
                adapterStatus,
                queryOutcome,
                env.RawHex,
                IsDurablyConfirmed: env.EvidenceReference is { IsPersisted: true });

            var key = MeasurementChannelKey.FromObservation(obs, sessionId);
            _capabilityTracker.IngestObservation(obs);
            _freshnessTracker.TryRecordObservation(key, obs, out ChannelFreshnessSnapshot? snap, hostReceiptUtcOverride: obs.ObservedUtc);
            _channelCommittedRefs[key] = env.EvidenceReference is { IsPersisted: true } ? env.EvidenceReference : null;
            // v1 storage records lack ADR 0003 t2/t4 exchange timing metadata; keep null so UI displays "Unavailable".
            _channelTimings[key] = null;

            RouteObservationToChannelItem(key, obs, snap);
        }

        _freshnessTracker.MarkAcquisitionStopped();
        RefreshChannelItemSummariesFromTracker();
        ApplyChannelFilter();
        UpdateSelectedChannelDisplay();
        DrawRollingChartForSelectedChannel();
    }

    private void ViewCapturedFaultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_lastWorkspaceRoot) && !string.IsNullOrWhiteSpace(_lastSessionId))
        {
            OpenCapturedFaults?.Invoke(_lastWorkspaceRoot, _lastSessionId);
        }
    }
}
