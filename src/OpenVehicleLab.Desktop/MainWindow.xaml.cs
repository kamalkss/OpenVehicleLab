using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using OpenVehicleLab.Desktop.Baselines;
using OpenVehicleLab.Desktop.Themes;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Context;
using OpenVehicleLab.Desktop.Lifecycle;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// Main engineering window coordinating offline fault investigation, grouped sensor exploration & history,
/// clock-separated charting, persistent local research notes, and immutable SQLite raw evidence inspection.
/// </summary>
public partial class MainWindow : Window, IDisposable
{
    private readonly string? _initialWorkspace;
    private readonly string? _initialSessionId;
    private readonly bool _loadDemoOnStartup;
    private readonly List<string> _manualDtcs = [];
    private readonly Dictionary<string, ImportedDtcContext> _importedDtcContexts = new(StringComparer.OrdinalIgnoreCase);
    private readonly LocalResearchNoteStore _noteStore;
    private readonly LocalGuidedInvestigationStore _guidedStore;
    private readonly LocalVehicleHistoryStore _historyStore;
    private readonly SessionSwitchCoordinator _sessionSwitchCoordinator = new();
    private readonly SessionComparisonSelectionState _comparisonSelection = new();
    private readonly CancellationTokenSource _windowShutdownCts = new();
    private readonly bool _loadEnhancedDemoOnStartup;
    private HwndSource? _hwndSource;
    private bool _powerEventsSubscribed;

    private LoadedDiagnosticSession? _loadedSession;
    private SessionReference? _activeSessionReference;
    private DiagnosticInvestigationReport _currentReport;
    private VehicleApplicabilityProfile _currentProfile = VehicleApplicabilityProfile.Unknown;
    private VehicleDefinitionPack? _activeVehicleDefinition;
    private DiagnosticReplayWindow _sampleWindow = DiagnosticReplayWindow.Default;
    private GuidedInvestigationEvaluation? _currentGuidedEvaluation;
    private List<GuidedHypothesisGridRow> _guidedRows = [];
    private SessionComparisonResult? _lastSessionComparison;
    private IReadOnlyList<DiagnosticSensorCatalogRow> _allSensorRows = [];
    private string? _activeWorkspace;
    private string? _notesLoadWarning;
    private string? _historyLoadWarning;
    private string? _guidedLoadWarning;
    private bool _suppressSessionChange;
    private bool _suppressClockSegmentChange;
    private bool _suppressCompareChange;
    private long _uiOpenGeneration;
    private long _compareGeneration;
    private bool _isShuttingDown;
    private bool _shutdownCompleted;
    private volatile bool _isClosed;
    private volatile bool _disposed;

    internal TimeSpan AcquisitionShutdownTimeout { get; set; } = AcquisitionLifecycleController.DefaultShutdownTimeout;
    internal AcquisitionShutdownOutcome? LastShutdownOutcome { get; private set; }
    internal string? ShutdownWarning { get; private set; }
    internal Action<string, string>? ErrorNotifier { get; set; }
    internal Action<string, string>? WarningPresenter { get; set; }
    internal Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>>? SessionOpenerOverride { get; set; }
    internal string? ActiveWorkspace => _activeWorkspace;
    internal LoadedDiagnosticSession? LoadedSession => _loadedSession;
    internal SessionReference? ActiveSessionReference => _activeSessionReference;
    internal DiagnosticInvestigationReport CurrentReport => _currentReport;
    internal SessionComparisonSelectionState ComparisonSelectionState => _comparisonSelection;

    /// <summary>Implemented only in the desk-bench build (OvlBench=true); otherwise the call is removed.</summary>
    partial void InitializeBench();

    partial void HideBenchView();

    partial void InitializeCar();

    partial void HideCarView();

    /// <summary>The car monitor in use. Always null in ordinary builds.</summary>
    private AcquisitionMonitor? CarMonitor { get; set; }

    /// <summary>Stops whatever else the car view is running before the window closes. Null in ordinary builds.</summary>
    internal Func<Task>? CarViewShutdown { get; set; }

    public MainWindow()
        : this(null, null, false, false)
    {
    }

    public MainWindow(string? initialWorkspace, string? initialSessionId, bool loadDemoOnStartup, bool loadEnhancedDemoOnStartup = false)
        : this(initialWorkspace, initialSessionId, loadDemoOnStartup, loadEnhancedDemoOnStartup, historyStore: null, noteStore: null, guidedStore: null)
    {
    }

    internal MainWindow(
        string? initialWorkspace,
        string? initialSessionId,
        bool loadDemoOnStartup,
        bool loadEnhancedDemoOnStartup,
        LocalVehicleHistoryStore? historyStore,
        LocalResearchNoteStore? noteStore = null,
        LocalGuidedInvestigationStore? guidedStore = null)
    {
        InitializeComponent();
        Title = $"OpenVehicleLab {AppVersion.Current} — Local Automotive Diagnostic Workbench";
        InitializeMonitorModes();
        InitializeCarFiles();
        if (Application.Current is { } application && application.Dispatcher.CheckAccess())
        {
            ShowThemeChoice(ThemeService.ActiveIn(application.Resources));
        }

        InitializeBench();
        InitializeCar();
        _historyStore = historyStore ?? new LocalVehicleHistoryStore();
        _noteStore = noteStore ?? new LocalResearchNoteStore();
        _guidedStore = guidedStore ?? new LocalGuidedInvestigationStore();
        _initialWorkspace = initialWorkspace;
        _initialSessionId = initialSessionId;
        _loadDemoOnStartup = loadDemoOnStartup;
        _loadEnhancedDemoOnStartup = loadEnhancedDemoOnStartup;

        LoadVehicleProfileIntoForm(_currentProfile);
        _currentReport = OfflineDiagnosticInvestigator.Investigate(_currentProfile, _manualDtcs, null);
        InitializeSensorFilterDropdowns();
        InitializeHistoryControls();
        NotesPathText.Text = $"Local JSON store: {_noteStore.FilePath}";
        ReloadResearchNotesGrid();
        RenderReport(_currentReport, snapshot: null);
        if (TryGetActiveContextWarningSummary() is { } startupContextWarning)
        {
            FooterStatusText.Text = $"WARNING: {startupContextWarning}";
        }

        Monitor.LoadDemo = async () => await LoadSyntheticDemoSessionAsync();
        Monitor.Inspect = InspectSample;
        Monitor.OpenDatabase = () => OpenDatabaseButton_Click(this, new RoutedEventArgs());
        Monitor.ImportCsv = () => ImportCsvButton_Click(this, new RoutedEventArgs());
        ConnectDiagnosticsViews();
        InitializeStart();
        Monitor.ShowFaults = () => MainTabs.SelectedItem = FaultTab;
        SimulatorMonitor.OpenCapturedSession = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, MonitorTab);
        SimulatorMonitor.InspectCapturedEvidence = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, EvidenceTab);
        SimulatorMonitor.OpenCapturedFaults = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, FaultTab);
        CanMonitor.ActiveWorkspace = () => _activeWorkspace;
        CanMonitor.ActiveSession = () => _activeSessionReference;
        CanMonitor.Announce = message => FooterStatusText.Text = message;
        Loaded += MainWindow_Loaded;
        Closing += MainWindow_Closing;
        Closed += MainWindow_Closed;
        SystemEvents.PowerModeChanged += SystemEvents_PowerModeChanged;
        _powerEventsSubscribed = true;
    }

    private void SystemEvents_PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend && !_disposed && !_isClosed)
        {
            _ = ObserveBackgroundAbortAsync(
                CanMonitor.HandleSystemSuspendAsync(AcquisitionShutdownTimeout),
                "SystemSuspend");
        }
    }

    private IntPtr MainWindow_WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmDeviceChange = 0x0219;
        const int DbtDeviceRemoveComplete = 0x8004;
        // Fail closed on any DBT_DEVICEREMOVECOMPLETE broadcast while a capture is active:
        // Windows does not guarantee per-port identity in the basic wParam notification, so
        // aborting boundedly avoids missing a silent USB endpoint unplug.
        if (msg == WmDeviceChange && wParam.ToInt32() == DbtDeviceRemoveComplete && !_disposed && !_isClosed)
        {
            _ = ObserveBackgroundAbortAsync(
                CanMonitor.HandleDeviceRemovalAsync(deadline: AcquisitionShutdownTimeout),
                "DeviceRemoval");
        }

        return IntPtr.Zero;
    }

    private static async Task ObserveBackgroundAbortAsync(Task abortTask, string source)
    {
        try
        {
            await abortTask.ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // Window/controller already disposed during shutdown.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Closed-policy {source} abort handler encountered an error: {ex.Message}");
        }
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_shutdownCompleted || _disposed)
        {
            return;
        }

        if (_isShuttingDown)
        {
            e.Cancel = true;
            return;
        }

        CancelWindowShutdownToken();
        Task<AcquisitionShutdownOutcome> simShutdownTask = SimulatorMonitor.ShutdownAsync(AcquisitionShutdownTimeout);
        Task canShutdownTask = CanMonitor.ShutdownAsync(AcquisitionShutdownTimeout);
        if (CarViewShutdown is not null)
        {
            canShutdownTask = Task.WhenAll(canShutdownTask, CarViewShutdown());
        }

        if (CarMonitor is not null)
        {
            simShutdownTask = PreferCarOutcomeAsync(simShutdownTask, CarMonitor.ShutdownAsync(AcquisitionShutdownTimeout));
        }

        if (simShutdownTask.IsCompletedSuccessfully && canShutdownTask.IsCompletedSuccessfully)
        {
            ApplyShutdownOutcome(simShutdownTask.Result);
            _shutdownCompleted = true;
            return;
        }

        e.Cancel = true;
        _isShuttingDown = true;
        HeaderToolbarBorder.IsEnabled = false;
        MainTabs.IsEnabled = false;
        SimulatorMonitor.IsEnabled = false;
        FooterStatusText.Text = "Stopping active acquisition and finalizing SQLite session...";
        _ = CompleteShutdownAndCloseAsync(AwaitBothShutdownsAsync(simShutdownTask, canShutdownTask));
    }

    /// <summary>Waits for both and reports the one that needs attention, the car first.</summary>
    private static async Task<AcquisitionShutdownOutcome> PreferCarOutcomeAsync(
        Task<AcquisitionShutdownOutcome> simulator,
        Task<AcquisitionShutdownOutcome> car)
    {
        AcquisitionShutdownOutcome carOutcome = await car.ConfigureAwait(true);
        AcquisitionShutdownOutcome simulatorOutcome = await simulator.ConfigureAwait(true);
        return simulatorOutcome.RequiresRecoveryInspection && !carOutcome.RequiresRecoveryInspection ? simulatorOutcome : carOutcome;
    }

    private static async Task<AcquisitionShutdownOutcome> AwaitBothShutdownsAsync(
        Task<AcquisitionShutdownOutcome> simShutdownTask,
        Task canShutdownTask)
    {
        AcquisitionShutdownOutcome outcome = await simShutdownTask.ConfigureAwait(true);
        await canShutdownTask.ConfigureAwait(true);
        return outcome;
    }

    private async Task CompleteShutdownAndCloseAsync(Task<AcquisitionShutdownOutcome> shutdownTask)
    {
        try
        {
            AcquisitionShutdownOutcome outcome = await shutdownTask.ConfigureAwait(true);
            ApplyShutdownOutcome(outcome);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            string warning = $"WARNING: Acquisition shutdown encountered an unexpected error and requires recovery inspection: {ex.Message}";
            ShutdownWarning = warning;
            FooterStatusText.Text = warning;
            Trace.TraceWarning(warning);
        }
        finally
        {
            _isShuttingDown = false;
            _shutdownCompleted = true;
        }

        if (!_disposed && !_isClosed)
        {
            await Dispatcher.Yield(DispatcherPriority.Normal);
            if (!_disposed && !_isClosed)
            {
                Close();
            }
        }
    }

    private void ApplyShutdownOutcome(AcquisitionShutdownOutcome outcome)
    {
        LastShutdownOutcome = outcome;
        if (outcome.RequiresRecoveryInspection)
        {
            string warning = string.IsNullOrWhiteSpace(outcome.FailureDetail)
                ? $"WARNING: Acquisition shutdown for session '{outcome.SessionId ?? "(unknown)"}' did not confirm SQLite finalization and requires recovery inspection."
                : $"WARNING: Acquisition shutdown for session '{outcome.SessionId ?? "(unknown)"}' requires recovery inspection. {outcome.FailureDetail}";
            ShutdownWarning = warning;
            FooterStatusText.Text = warning;
            Trace.TraceWarning(warning);
        }
        else if (!string.IsNullOrWhiteSpace(outcome.FailureDetail))
        {
            FooterStatusText.Text = $"Acquisition shutdown completed ({outcome.StateAtShutdownStart}): {outcome.FailureDetail}";
        }
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_powerEventsSubscribed)
        {
            SystemEvents.PowerModeChanged -= SystemEvents_PowerModeChanged;
            _powerEventsSubscribed = false;
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(MainWindow_WndProc);
            _hwndSource = null;
        }

        CancelWindowShutdownToken();
        _windowShutdownCts.Dispose();
        _sessionSwitchCoordinator.Dispose();
        SimulatorMonitor.Dispose();
        CarMonitor?.Dispose();
        CanMonitor.Dispose();
        GC.SuppressFinalize(this);
    }

    private void CancelWindowShutdownToken()
    {
        try
        {
            if (!_windowShutdownCts.IsCancellationRequested)
            {
                _windowShutdownCts.Cancel();
                Discovery.Model.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // Window already disposed.
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_hwndSource is null && PresentationSource.FromVisual(this) is HwndSource source)
        {
            _hwndSource = source;
            _hwndSource.AddHook(MainWindow_WndProc);
        }

        if (_loadEnhancedDemoOnStartup)
        {
            await LoadSyntheticEnhancedDemoSessionAsync();
            MainTabs.SelectedItem = MonitorTab;
            return;
        }

        if (_loadDemoOnStartup)
        {
            await LoadSyntheticDemoSessionAsync();
            MainTabs.SelectedItem = MonitorTab;
            return;
        }

        if (!string.IsNullOrWhiteSpace(_initialWorkspace) && !string.IsNullOrWhiteSpace(_initialSessionId))
        {
            await OpenSessionAsync(_initialWorkspace, _initialSessionId);
        }
    }

    private async void OpenWorkspaceButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select OpenVehicleLab Workspace Folder" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await OpenWorkspaceAsync(dialog.FolderName);
    }

    internal async Task OpenWorkspaceAsync(string workspace)
    {
        if (string.IsNullOrWhiteSpace(workspace))
        {
            return;
        }

        IReadOnlyList<SessionReference> sessions = DesktopSessionService.ListSessionReferences(workspace);
        if (sessions.Count == 0)
        {
            ShowError(
                "OpenVehicleLab",
                $"No committed SQLite sessions ({WorkspacePaths.DatabaseFileName}) found under '{SessionReference.NormalizeWorkspaceRoot(workspace)}\\sessions'.");
            return;
        }

        await OpenSessionCoreAsync(sessions[0]).ConfigureAwait(true);
    }

    private async void OpenDatabaseButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"Open {WorkspacePaths.DatabaseFileName} (Read-Only Replay)",
            Filter = $"SQLite Session Database ({WorkspacePaths.DatabaseFileName})|{WorkspacePaths.DatabaseFileName}|SQLite Databases (*.sqlite)|*.sqlite",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        await OpenDatabaseFileAsync(dialog.FileName);
    }

    internal async Task OpenDatabaseFileAsync(string sqliteFilePath)
    {
        if (!DesktopSessionService.TryResolveFromDatabaseFile(sqliteFilePath, out string workspace, out string sessionId))
        {
            ShowError(
                "Unsupported Database Layout",
                $"Expected a standard OpenVehicleLab session layout: <workspace>\\sessions\\<sessionId>\\{WorkspacePaths.DatabaseFileName}");
            return;
        }

        await OpenSessionCoreAsync(new SessionReference(workspace, sessionId)).ConfigureAwait(true);
    }

    private async void SessionSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSessionChange)
        {
            return;
        }

        if (SessionSelector.SelectedItem is SessionReference selected && !selected.IsLegacyAmbiguous)
        {
            await OpenSessionCoreAsync(selected).ConfigureAwait(true);
        }
    }

    private async void LoadDemoButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadSyntheticDemoSessionAsync();
    }

    private async void LoadEnhancedDemoButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadSyntheticEnhancedDemoSessionAsync();
    }

    private async void ImportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new ImportCsvWindow(_activeWorkspace) { Owner = this };
        if (dialog.ShowDialog() != true || string.IsNullOrWhiteSpace(dialog.ImportedWorkspaceRoot) || string.IsNullOrWhiteSpace(dialog.ImportedSessionId))
        {
            return;
        }

        await OpenSessionAsync(dialog.ImportedWorkspaceRoot, dialog.ImportedSessionId);
        if (_loadedSession is not null
            && string.Equals(_loadedSession.SessionId, dialog.ImportedSessionId, StringComparison.Ordinal))
        {
            MainTabs.SelectedItem = SensorTab;
        }
    }

    private async void PasteMultiDtcButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new MultiDtcEntryWindow { Owner = this };
        if (dialog.ShowDialog() != true || dialog.ParsedEntries.Count == 0)
        {
            return;
        }

        foreach (ImportedDtcContext ctx in dialog.ParsedEntries)
        {
            _importedDtcContexts[ctx.Code] = ctx;
            if (!_manualDtcs.Contains(ctx.Code, StringComparer.OrdinalIgnoreCase))
            {
                _manualDtcs.Add(ctx.Code);
            }
        }

        await ReinvestigateCurrentAsync();
        MainTabs.SelectedItem = FaultTab;
        SelectFaultCode(dialog.ParsedEntries[0].Code);
        FooterStatusText.Text = string.Create(CultureInfo.InvariantCulture, $"Added {dialog.ParsedEntries.Count} fault code(s) as unverified scan-tool/pasted report.");
    }

    private async Task LoadSyntheticDemoSessionAsync()
    {
        if (!GuardNoActiveAcquisition("generate a synthetic demo recording"))
        {
            return;
        }

        long uiGen = Interlocked.Increment(ref _uiOpenGeneration);
        string effectiveWorkspace = WorkspaceForDemo;
        string sessionId = $"demo-obd-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var target = new SessionReference(effectiveWorkspace, sessionId);
        VehicleApplicabilityProfile profileSnapshot = ProfileFor(target);
        string[] manualDtcsSnapshot = [.. _manualDtcs];

        SetBusyState(true, "Generating multi-point offline synthetic diagnostic session in SQLite...");
        try
        {
            var outcome = await _sessionSwitchCoordinator.SwitchAsync(
                target,
                async (req, ct) =>
                {
                    Directory.CreateDirectory(req.WorkspaceRoot!);
                    var store = new SqliteSessionStore(req.WorkspaceRoot!);
                    await using var source = new SyntheticObdTimeSeriesSource();
                    RecordingResult recording = await RecordingCoordinator
                        .RecordAsync(source, store, RecordingOptions.Default, req.SessionId, ct)
                        .ConfigureAwait(false);
                    if (!recording.FinalizationConfirmed)
                    {
                        throw new IOException($"Synthetic demo session '{req.SessionId}' failed to finalize cleanly: {recording.FailureDetail}");
                    }

                    return await DesktopSessionService
                        .OpenSessionReadOnlyAsync(req.WorkspaceRoot!, req.SessionId, profileSnapshot, manualDtcsSnapshot, ct)
                        .ConfigureAwait(false);
                }).ConfigureAwait(true);

            if (_disposed || _isClosed || _isShuttingDown || outcome.SupersededOrCanceled)
            {
                return;
            }

            if (!outcome.Committed || outcome.ActiveSession is null || outcome.ActiveReference is null)
            {
                SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
                ShowError("Synthetic Demo Failed", outcome.Error?.Message ?? "Failed to load synthetic demo session.");
                return;
            }

            AdoptCar(outcome.ActiveSession, profileSnapshot, recognized: false);
            CommitActiveSessionToUi(
                outcome.ActiveSession,
                outcome.ActiveReference,
                $"Loaded synthetic offline demo session '{outcome.ActiveSession.SessionId}' (read-only replay verified).");
        }
        finally
        {
            if (!_disposed && !_isClosed && !_isShuttingDown && uiGen == Volatile.Read(ref _uiOpenGeneration))
            {
                SetBusyState(false);
            }
        }
    }

    private async Task LoadSyntheticEnhancedDemoSessionAsync()
    {
        if (!GuardNoActiveAcquisition("generate a synthetic enhanced demo recording"))
        {
            return;
        }

        long uiGen = Interlocked.Increment(ref _uiOpenGeneration);
        string effectiveWorkspace = WorkspaceForDemo;
        string sessionId = $"demo-uds-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var target = new SessionReference(effectiveWorkspace, sessionId);
        VehicleApplicabilityProfile synthProfile = SyntheticEnhancedDiagnosticSource.CreateSyntheticVehicleProfile();
        VehicleDefinitionPack synthPack = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack();
        string[] manualDtcsSnapshot = [.. _manualDtcs];

        SetBusyState(true, "Generating offline synthetic UDS 0x19/0x22 + OBD diagnostic session in SQLite...");
        try
        {
            var outcome = await _sessionSwitchCoordinator.SwitchAsync(
                target,
                async (req, ct) =>
                {
                    Directory.CreateDirectory(req.WorkspaceRoot!);
                    var store = new SqliteSessionStore(req.WorkspaceRoot!);
                    await using var source = new SyntheticEnhancedDiagnosticSource();
                    RecordingResult recording = await RecordingCoordinator
                        .RecordAsync(source, store, RecordingOptions.Default, req.SessionId, ct)
                        .ConfigureAwait(false);
                    if (!recording.FinalizationConfirmed)
                    {
                        throw new IOException($"Synthetic enhanced demo session '{req.SessionId}' failed to finalize cleanly: {recording.FailureDetail}");
                    }

                    return await DesktopSessionService
                        .OpenSessionReadOnlyAsync(req.WorkspaceRoot!, req.SessionId, synthProfile, manualDtcsSnapshot, synthPack, ct)
                        .ConfigureAwait(false);
                }).ConfigureAwait(true);

            if (_disposed || _isClosed || _isShuttingDown || outcome.SupersededOrCanceled)
            {
                return;
            }

            if (!outcome.Committed || outcome.ActiveSession is null || outcome.ActiveReference is null)
            {
                SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
                ShowError("Enhanced Synthetic Demo Failed", outcome.Error?.Message ?? "Failed to load enhanced synthetic demo session.");
                return;
            }

            LoadVehicleProfileIntoForm(synthProfile);
            _activeVehicleDefinition = synthPack;
            RefreshVehicleDefinitionStatusUi();
            CommitActiveSessionToUi(
                outcome.ActiveSession,
                outcome.ActiveReference,
                $"Loaded synthetic enhanced UDS demo session '{outcome.ActiveSession.SessionId}' (SyntheticFixture only — not real OEM data).");
        }
        finally
        {
            if (!_disposed && !_isClosed && !_isShuttingDown && uiGen == Volatile.Read(ref _uiOpenGeneration))
            {
                SetBusyState(false);
            }
        }
    }

    internal async Task OpenSessionAsync(string workspaceRoot, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(sessionId))
        {
            SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
            ShowError("Invalid Session Selection", "Both workspace root and session ID are required.");
            return;
        }

        if (SessionOpenerOverride is null)
        {
            SessionResolutionResult resolution = SessionWorkspaceResolver.ResolveInWorkspace(workspaceRoot, sessionId);
            if (!resolution.IsResolved || resolution.ResolvedReference is null)
            {
                SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
                ShowError("Failed to Open Session", resolution.DiagnosticMessage);
                return;
            }

            await OpenSessionCoreAsync(resolution.ResolvedReference).ConfigureAwait(true);
            return;
        }

        await OpenSessionCoreAsync(new SessionReference(workspaceRoot, sessionId)).ConfigureAwait(true);
    }

    private async Task<bool> OpenSessionCoreAsync(SessionReference target)
    {
        if (!GuardNoActiveAcquisition("open another recording"))
        {
            SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
            return false;
        }

        if (target.IsLegacyAmbiguous || string.IsNullOrWhiteSpace(target.WorkspaceRoot))
        {
            SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
            ShowError("Ambiguous Session Reference", $"Session '{target.SessionId}' lacks a workspace root and cannot be opened without disambiguation.");
            return false;
        }

        long uiGen = Interlocked.Increment(ref _uiOpenGeneration);
        VehicleApplicabilityProfile profileSnapshot = ProfileFor(target);
        bool recognizeCar = !IsOpenNow(target);
        string[] manualDtcsSnapshot = [.. _manualDtcs];
        VehicleDefinitionPack? vehicleDefSnapshot = _activeVehicleDefinition;
        DiagnosticReplayWindow sampleWindowSnapshot = _sampleWindow;
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> opener = SessionOpenerOverride
            ?? ((req, ct) => DesktopSessionService.OpenSessionReadOnlyAsync(
                req.WorkspaceRoot!,
                req.SessionId,
                profileSnapshot,
                manualDtcsSnapshot,
                vehicleDefSnapshot,
                sampleWindowSnapshot,
                recognizeCar,
                ct));

        SetBusyState(true, $"Opening '{target.SessionId}' @ '{target.WorkspaceRoot}' read-only...");
        try
        {
            var outcome = await _sessionSwitchCoordinator.SwitchAsync(target, opener).ConfigureAwait(true);
            if (_disposed || _isClosed || _isShuttingDown || outcome.SupersededOrCanceled)
            {
                return false;
            }

            if (!outcome.Committed || outcome.ActiveSession is null || outcome.ActiveReference is null)
            {
                SyncWorkspaceSessionSelector(_activeWorkspace, _activeSessionReference);
                ShowError("Failed to Open Session", outcome.Error?.Message ?? $"Could not open '{target.SessionId}'.");
                return false;
            }

            AdoptCar(outcome.ActiveSession, profileSnapshot, recognizeCar);
            CommitActiveSessionToUi(
                outcome.ActiveSession,
                outcome.ActiveReference,
                $"Opened '{outcome.ActiveReference.SessionId}' @ '{outcome.ActiveReference.WorkspaceRoot}' read-only ({outcome.ActiveSession.Report.ObservedRawResponses.Length} raw envelopes).");
            return true;
        }
        finally
        {
            if (!_disposed && !_isClosed && !_isShuttingDown && uiGen == Volatile.Read(ref _uiOpenGeneration))
            {
                SetBusyState(false);
            }
        }
    }

    private void CommitActiveSessionToUi(
        LoadedDiagnosticSession loaded,
        SessionReference activeReference,
        string footerMessage)
    {
        _loadedSession = loaded;
        _activeSessionReference = activeReference;
        _activeWorkspace = activeReference.WorkspaceRoot;
        SimulatorMonitor.SetWorkspaceRoot(_activeWorkspace);
        SyncWorkspaceSessionSelector(_activeWorkspace, activeReference);
        CanMonitor.OnActiveSessionChanged(activeReference);
        RenderReport(loaded.Report, loaded.Snapshot);
        LeaveStart();
        footerMessage = StatusFor(footerMessage, $"Opened '{NameOfOpenRecording()}'.");
        FooterStatusText.Text = TryGetActiveContextWarningSummary() is { } contextWarning
            ? $"{footerMessage} | WARNING: {contextWarning}"
            : footerMessage;
    }

    private async void AddManualDtcButton_Click(object sender, RoutedEventArgs e)
    {
        await SubmitManualDtcAsync();
    }

    private async void ManualDtcInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await SubmitManualDtcAsync();
        }
    }

    internal async Task SubmitManualDtcAsync()
    {
        string code = ManualDtcInput.Text.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(code))
        {
            return;
        }

        if (!ObdDtcParser.TryParseManual(code, out ParsedDiagnosticTroubleCode? parsed, out string? error) || parsed is null)
        {
            ShowError("Invalid DTC Format", $"'{code}' was rejected: {error}");
            return;
        }

        if (!_manualDtcs.Contains(parsed.DisplayCode, StringComparer.OrdinalIgnoreCase))
        {
            _manualDtcs.Add(parsed.DisplayCode);
        }

        ManualDtcInput.Clear();
        await ReinvestigateCurrentAsync();
        MainTabs.SelectedItem = FaultTab;
        SelectFaultCode(parsed.DisplayCode);
    }

    private async void ClearManualDtcsButton_Click(object sender, RoutedEventArgs e)
    {
        _manualDtcs.Clear();
        _importedDtcContexts.Clear();
        await ReinvestigateCurrentAsync();
    }

    private void LoadSyntheticProfileButton_Click(object sender, RoutedEventArgs e)
    {
        LoadVehicleProfileIntoForm(SyntheticEnhancedDiagnosticSource.CreateSyntheticVehicleProfile());
        RefreshVehicleDefinitionStatusUi();
    }

    private async void LoadDefinitionFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open Local Vehicle Definition Pack (JSON)",
            Filter = "Vehicle definition JSON (*.json)|*.json|All files (*.*)|*.*",
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        _currentProfile = BuildProfileFromForm();
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromFile(dialog.FileName, _currentProfile);
        if (!result.IsValid || result.Pack is null)
        {
            _activeVehicleDefinition = null;
            RefreshVehicleDefinitionStatusUi(result);
            ShowError("Invalid Vehicle Definition", string.Join("\n", result.Errors));
            return;
        }

        _activeVehicleDefinition = result.Pack;
        await ReinvestigateCurrentAsync();
        FooterStatusText.Text = $"Loaded vehicle definition '{result.Pack.DefinitionId}' v{result.Pack.DefinitionVersion} ({result.ApplicabilityStatus}).";
    }

    private async void LoadSyntheticDefinitionButton_Click(object sender, RoutedEventArgs e)
    {
        _activeVehicleDefinition = SyntheticEnhancedDiagnosticSource.CreateSyntheticDemoPack();
        await ReinvestigateCurrentAsync();
        FooterStatusText.Text = $"Loaded synthetic demo vehicle definition '{_activeVehicleDefinition.DefinitionId}'.";
    }

    private async void ClearDefinitionButton_Click(object sender, RoutedEventArgs e)
    {
        _activeVehicleDefinition = null;
        await ReinvestigateCurrentAsync();
        FooterStatusText.Text = "Cleared active local vehicle definition pack.";
    }

    private void ResetProfileButton_Click(object sender, RoutedEventArgs e)
    {
        LoadVehicleProfileIntoForm(VehicleApplicabilityProfile.Unknown);
        RefreshVehicleDefinitionStatusUi();
    }

    private async void ApplyProfileButton_Click(object sender, RoutedEventArgs e)
    {
        await ReinvestigateCurrentAsync();
        FooterStatusText.Text = "Updated vehicle profile and refreshed offline diagnostic report.";
    }

    private async Task ReinvestigateCurrentAsync()
    {
        _currentProfile = BuildProfileFromForm();
        if (_loadedSession is not null)
        {
            await OpenSessionAsync(_loadedSession.WorkspaceRoot, _loadedSession.SessionId);
            return;
        }

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            _currentProfile,
            _manualDtcs,
            responses: null,
            vehicleDefinition: _activeVehicleDefinition);
        RenderReport(report, snapshot: null);
    }

    private void RenderReport(
        DiagnosticInvestigationReport report,
        SessionInspectionSnapshot? snapshot)
    {
        _currentReport = report;
        ShowReportState();
        ModuleMap.Show(report);
        Discovery.ShowSession(_loadedSession, _currentProfile);
        UpdateSessionBanner(report, snapshot);
        RefreshVehicleDefinitionStatusUi(report.VehicleDefinitionValidation);

        // Tab 2: Fault Codes & Related Signals
        List<FaultCodeRow> dtcRows = BuildFaultCodeRows(report);
        FaultCodesGrid.ItemsSource = dtcRows;
        if (dtcRows.Count > 0)
        {
            FaultCodesGrid.SelectedIndex = 0;
        }
        else
        {
            DtcDetailHeader.Text = "No diagnostic trouble codes in current session or manual entry.";
            DtcDetailBody.Text = report.CalculatedFindings.Length > 0
                ? "Sensor anomaly findings exist below even without an associated DTC."
                : "Enter a manual DTC above (for example P0171, P0301, P1604) or click 'OBD Demo' / 'Enhanced Demo'.";
            RelatedSignalsGrid.ItemsSource = Array.Empty<RelatedSignalRow>();
            ClearGuidedInvestigationUi();
        }

        AnomalyFindingsGrid.ItemsSource = report.CalculatedFindings;
        _renderingReport = true;
        ShowRulesAndSignals(report, snapshot);
        ShowCarFiles(report);

        // Tab 3: Grouped Sensor Overview + Measurement History + Chart
        _allSensorRows = DiagnosticSensorCatalogBuilder.Build(report);
        Monitor.LoadReport(report, _allSensorRows, dtcRows.Count);
        _renderingReport = false;
        ShowSchematics();
        PopulateCompareWithChoices();
        ApplySensorFilters();
        ShowSensors();

        // Update related signals now that _allSensorRows is built
        if (FaultCodesGrid.SelectedItem is FaultCodeRow selectedDtc)
        {
            RelatedSignalsGrid.ItemsSource = FaultInvestigationFormatter.BuildRelatedSignals(selectedDtc, _allSensorRows);
        }

        // Tab 4: Research
        RefreshResearchPanel(dtcRows.FirstOrDefault()?.DisplayCode);

        // Tab 5: History & Compare
        RefreshHistoryAndCompareUi();

        // Tab 6: Original Evidence & Quality
        RenderEvidenceTab(report, snapshot);
    }

    private void UpdateSessionBanner(
        DiagnosticInvestigationReport report,
        SessionInspectionSnapshot? snapshot)
    {
        _contextReport = report.SessionId is null ? null : report;
        _contextSnapshot = snapshot;
        ShowContext();

        if (report.SessionId is null)
        {
            SessionFacts.Visibility = Visibility.Collapsed;
            SessionBannerText.Visibility = Visibility.Visible;
            SessionBannerText.Text = _manualDtcs.Count > 0
                ? $"Manual Offline Investigation • {_manualDtcs.Count} manual code(s) • No SQLite session loaded."
                : "Open a workspace, SQLite file or CSV recording. Choose OBD demo to explore synthetic readings.";
            return;
        }

        string completeness = snapshot?.Completeness.ToString() ?? "Unknown";
        string partialNote = report.IsPartialAnalysis
            ? $" • PARTIAL ANALYSIS ({report.PartialAnalysisReason})"
            : string.Empty;
        string manualOverlayNote = _manualDtcs.Count > 0
            ? $" | Manual/Pasted Overlay: {_manualDtcs.Count} code(s) (not from SQLite)"
            : string.Empty;
        string workspaceNote = string.IsNullOrWhiteSpace(_activeWorkspace)
            ? string.Empty
            : $" | Workspace: {_activeWorkspace}";
        SessionBannerText.Text =
            $"Session: {report.SessionId}{workspaceNote} | Completeness: {completeness} | Clock Segments: {report.ClockSegments.Length} | Raw Envelopes: {report.ObservedRawResponses.Length} | Digest: {ShortDigest(report.EvidenceDigest)}{partialNote}{manualOverlayNote}";
        ShowSessionFacts(
        [
            ("Session", report.SessionId),
            ("Clock Segments", report.ClockSegments.Length.ToString(CultureInfo.InvariantCulture)),
            ("Raw Envelopes", report.ObservedRawResponses.Length.ToString(CultureInfo.InvariantCulture)),
            ("Digest", ShortDigest(report.EvidenceDigest)),
            ("Workspace", _activeWorkspace ?? string.Empty),
        ]);
    }

    private List<FaultCodeRow> BuildFaultCodeRows(DiagnosticInvestigationReport report)
    {
        var list = new List<FaultCodeRow>(report.ReportedDtcs.Length);
        foreach (ParsedDiagnosticTroubleCode dtc in report.ReportedDtcs)
        {
            DiagnosticKnowledgeEntry? knowledge = report.DtcKnowledgeMatches
                .FirstOrDefault(k => string.Equals(k.Code, dtc.BaseCode, StringComparison.OrdinalIgnoreCase));
            DiagnosticFreezeFrameAssociation? ff = report.FreezeFrameAssociations
                .FirstOrDefault(a =>
                    a.TriggeringDtc is not null
                    && string.Equals(a.TriggeringDtc.DisplayCode, dtc.DisplayCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(a.SourceEcu ?? string.Empty, dtc.ReportingEcu ?? string.Empty, StringComparison.OrdinalIgnoreCase));

            _importedDtcContexts.TryGetValue(dtc.DisplayCode, out ImportedDtcContext? importedCtx);
            bool isManualOnly = dtc.EvidenceReference?.IsManualInput == true;

            string ecu = isManualOnly
                ? (importedCtx?.ReportingEcu is not null ? $"Manual / Pasted ({importedCtx.ReportingEcu})" : "Manual / Pasted")
                : (dtc.ReportingEcu ?? (dtc.StatusCategory == DtcStatusCategory.ManualEntry ? "Manual / Pasted" : "(unknown ECU)"));
            string status = isManualOnly && importedCtx is not null
                ? $"Manual ({importedCtx.ReportedStatus})"
                : dtc.StatusCategory.ToString();
            string ns = dtc.Namespace switch
            {
                DtcNamespace.SaeJ2012Standard => "SAE J2012 Standard",
                DtcNamespace.ManufacturerSpecific => "Manufacturer Specific",
                DtcNamespace.RawProtocolSpecific => "Raw 3-Byte Protocol",
                DtcNamespace.Reserved => "SAE Reserved",
                _ => "Unknown",
            };
            string ffLabel = ff is null
                ? (isManualOnly
                    ? (!string.IsNullOrWhiteSpace(importedCtx?.FreezeFrameNote) ? "Note attached" : "-")
                    : "Unavailable")
                : string.Create(CultureInfo.InvariantCulture, $"Frame #{ff.FrameNumber} ({ff.Measurements.Length} PID)");
            string kTitle = CarKnowledge.For(report.VehicleProfile).Explain(dtc.DisplayCode, dtc.Namespace).Title;
            string rawAndStatus = dtc.ProtocolStatusByte.HasValue || dtc.StatusAvailabilityMask.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"{Convert.ToHexString(dtc.RawBytes.AsSpan())} s=0x{dtc.ProtocolStatusByte ?? 0:X2}/m=0x{dtc.StatusAvailabilityMask ?? 0:X2}")
                : Convert.ToHexString(dtc.RawBytes.AsSpan());
            string serviceLabel = dtc.ServiceId.HasValue
                ? string.Create(CultureInfo.InvariantCulture, $"0x{dtc.ServiceId.Value:X2}")
                : dtc.CodeFormat.StartsWith("UDS", StringComparison.Ordinal)
                    ? "0x19"
                    : dtc.StatusCategory switch
                    {
                        DtcStatusCategory.Stored => "0x03",
                        DtcStatusCategory.Pending => "0x07",
                        DtcStatusCategory.Permanent => "0x0A",
                        _ => "-",
                    };
            string appendIndexLabel = dtc.EvidenceReference?.AppendIndex is long appendIdx
                ? appendIdx.ToString(CultureInfo.InvariantCulture)
                : "-";

            list.Add(new FaultCodeRow(dtc, dtc.DisplayCode, ns, status, ecu, ffLabel, kTitle, dtc.SourceResponseHex, knowledge, ff, importedCtx, rawAndStatus, serviceLabel, appendIndexLabel));
        }

        return list;
    }

    private void FaultCodesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelectedFault();

    private void ShowSelectedFault()
    {
        if (FaultCodesGrid.SelectedItem is not FaultCodeRow row)
        {
            return;
        }

        DtcDetailHeader.Text = row.Knowledge is not null
            ? $"{row.DisplayCode} — {row.Knowledge.Title}"
            : $"{row.DisplayCode} — Unknown / Unmapped Description";
        DtcDetailBody.Text = FaultInvestigationFormatter.FormatDetails(row, _currentReport) + OwnFaultNote(row.DisplayCode);
        RelatedSignalsGrid.ItemsSource = FaultInvestigationFormatter.BuildRelatedSignals(row, _allSensorRows);
        RefreshGuidedInvestigationUi(row);
        RefreshResearchPanel(row.DisplayCode);
    }

    private void JumpToDtcEvidenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (FaultCodesGrid.SelectedItem is FaultCodeRow row && row.Code.EvidenceReference?.AppendIndex is long idx)
        {
            NavigateToOriginalEvidence(idx);
            return;
        }

        MessageBox.Show(this, "Selected DTC was entered manually and has no persisted SQLite response record.", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void InspectRelatedSignalButton_Click(object sender, RoutedEventArgs e)
    {
        NavigateToSelectedRelatedSensor();
    }

    private void RelatedSignalsGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        NavigateToSelectedRelatedSensor();
    }

    private void NavigateToSelectedRelatedSensor()
    {
        if (RelatedSignalsGrid.SelectedItem is not RelatedSignalRow related)
        {
            return;
        }

        SelectSensor(row => string.Equals(row.SignalId, related.SignalId, StringComparison.Ordinal)
            && (related.SourceEcu == "(not in session)" || string.Equals(row.SourceEcu, related.SourceEcu, StringComparison.Ordinal)));
    }

    private void InitializeSensorFilterDropdowns()
    {
        SensorSystemFilter.ItemsSource = new[]
        {
            "All Systems",
            "Engine & Combustion",
            "Fuel Delivery & Injection",
            "Air Intake & Throttle",
            "Ignition & Timing",
            "Cooling",
            "Lubrication",
            "Emissions & Oxygen Sensors",
            "Emissions & Readiness",
            "Electrical Power",
            "Vehicle Speed & Driveline",
            "Emissions & Capability Discovery",
            "Enhanced & Manufacturer Specific",
            "External Instruments",
            "General OBD / Other",
        };
        SensorSystemFilter.SelectedIndex = 0;

        SensorAvailabilityFilter.ItemsSource = new[]
        {
            "All States",
            "Supported (Measured)",
            "Supported (Not Measured)",
            "Supported (Undecoded)",
            "Unsupported",
            "Unavailable",
            "Unknown (Not Assessed)",
            "Requires Enhanced Diagnostics",
            "Requires External Measurement",
        };
        SensorAvailabilityFilter.SelectedIndex = 0;
    }

    private void SensorFilter_Changed(object sender, EventArgs e)
    {
        ApplySensorFilters();
    }

    private void ApplySensorFilters()
    {
        if (_currentReport is null)
        {
            return;
        }

        string query = SensorSearchBox.Text.Trim();
        string systemFilter = SensorSystemFilter.SelectedItem as string ?? "All Systems";
        string availFilter = SensorAvailabilityFilter.SelectedItem as string ?? "All States";

        IEnumerable<DiagnosticSensorCatalogRow> filtered = _allSensorRows.Where(row =>
        {
            if (systemFilter != "All Systems" && !string.Equals(row.VehicleSystem, systemFilter, StringComparison.Ordinal))
            {
                return false;
            }

            if (availFilter != "All States" && !string.Equals(row.AvailabilityDisplay, availFilter, StringComparison.Ordinal))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(query))
            {
                bool match = row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.SignalId.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.SourceEcu.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.ParameterDisplay.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || row.RelatedDtcs.Contains(query, StringComparison.OrdinalIgnoreCase);
                if (!match)
                {
                    return false;
                }
            }

            return true;
        });

        var view = new ListCollectionView(filtered.ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(DiagnosticSensorCatalogRow.VehicleSystem)));
        SensorsGrid.ItemsSource = view;
        if (view.Count > 0)
        {
            SensorsGrid.SelectedIndex = 0;
        }
        else
        {
            SensorHistoryGrid.ItemsSource = Array.Empty<DiagnosticSensorHistoryItem>();
            SignalChartRenderer.Show(
                SensorChart,
                ChartHeaderText,
                ChartEmptyReasonText,
                SignalChartProjection.Build(_currentReport, selectedRow: null));
        }
    }

    private void SensorsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectedSensorHistoryAndChart(requestedSegmentId: null);
    }

    private void ChartClockSegmentSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressClockSegmentChange || ChartClockSegmentSelector.SelectedItem is not int segId)
        {
            return;
        }

        UpdateSelectedSensorHistoryAndChart(requestedSegmentId: segId);
    }

    private void CompareWithSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCompareChange)
        {
            return;
        }

        UpdateSelectedSensorHistoryAndChart(requestedSegmentId: ChartClockSegmentSelector.SelectedItem as int?);
    }

    private void PopulateCompareWithChoices()
    {
        _suppressCompareChange = true;
        try
        {
            var list = new List<object> { "(Single signal)" };
            foreach (DiagnosticSensorCatalogRow r in _allSensorRows.Where(static r => r.ObservationCount > 0 && r.ServiceId != 0x02 && r.ParameterId != 0x03 && !r.SignalId.StartsWith("obd.o2_sensor_", StringComparison.Ordinal)))
            {
                list.Add(r);
            }

            CompareWithSelector.ItemsSource = list;
            CompareWithSelector.DisplayMemberPath = null;
            CompareWithSelector.SelectedIndex = 0;
        }
        finally
        {
            _suppressCompareChange = false;
        }
    }

    private void UpdateSelectedSensorHistoryAndChart(int? requestedSegmentId)
    {
        DiagnosticSensorCatalogRow? selected = SensorsGrid.SelectedItem as DiagnosticSensorCatalogRow;
        IReadOnlyList<DiagnosticSensorHistoryItem> history = DiagnosticSensorCatalogBuilder.BuildHistory(_currentReport, selected);
        SensorHistoryGrid.ItemsSource = history;
        SensorHistoryHeaderText.Text = selected is null
            ? "Selected Signal Measurement History"
            : $"Measurement History — {selected.DisplayName} ({selected.SourceEcu}, {selected.ServiceDisplay}, {history.Count} observation(s))";

        RenderActiveChart(requestedSegmentId, syncSegmentDropdown: true);
    }

    private void RenderActiveChart(int? requestedSegmentId, bool syncSegmentDropdown = false)
    {
        DiagnosticSensorCatalogRow? selected = SensorsGrid.SelectedItem as DiagnosticSensorCatalogRow;
        DiagnosticSensorCatalogRow? compareWith = CompareWithSelector.SelectedItem as DiagnosticSensorCatalogRow;
        if (compareWith is not null && !ReferenceEquals(compareWith, selected))
        {
            DualSignalChartProjection comp = DualSignalChartProjection.Build(_currentReport, selected, compareWith, requestedSegmentId);
            if (syncSegmentDropdown)
            {
                _suppressClockSegmentChange = true;
                try
                {
                    ChartClockSegmentSelector.ItemsSource = comp.AvailableClockSegments;
                    ChartClockSegmentSelector.SelectedItem = comp.ClockSegmentId;
                }
                finally
                {
                    _suppressClockSegmentChange = false;
                }
            }

            SignalChartRenderer.Show(SensorChart, ChartHeaderText, ChartEmptyReasonText, comp);
            return;
        }

        SignalChartProjection projection = SignalChartProjection.Build(_currentReport, selected, requestedSegmentId);
        if (syncSegmentDropdown)
        {
            _suppressClockSegmentChange = true;
            try
            {
                ChartClockSegmentSelector.ItemsSource = projection.AvailableClockSegments;
                ChartClockSegmentSelector.SelectedItem = projection.SelectedClockSegmentId;
            }
            finally
            {
                _suppressClockSegmentChange = false;
            }
        }

        SignalChartRenderer.Show(SensorChart, ChartHeaderText, ChartEmptyReasonText, projection);
    }

    private void ReplaySampleButton_Click(object sender, RoutedEventArgs e)
    {
        if (SensorsGrid.SelectedItem is DiagnosticSensorCatalogRow channel &&
            SensorHistoryGrid.SelectedItem is DiagnosticSensorHistoryItem sample)
        {
            SetMonitorMode(simulator: false);
            if (!Monitor.TrySelectSample(channel, sample))
            {
                return;
            }

            MainTabs.SelectedItem = MonitorTab;
            FooterStatusText.Text = $"Replay paused at record #{sample.AppendIndex}.";
            return;
        }

        FooterStatusText.Text = $"Select a recorded sample within the latest {SignalChartProjection.MaxDisplayPoints} readings of its segment. Snapshots and unidentified ECUs cannot be replayed.";
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ShowContext();
        if (!ReferenceEquals(e.Source, MainTabs))
        {
            return;
        }

        FollowPage(e);

        if (IsAnyMonitorRecording && !ReferenceEquals(MainTabs.SelectedItem, MonitorTab))
        {
            FooterStatusText.Text = "Background recording remains active; return to Monitor to inspect or stop.";
        }
    }

    private void MonitorModeReplayButton_Click(object sender, RoutedEventArgs e)
    {
        SetMonitorMode(simulator: false);
    }

    private void MonitorModeSimulatorButton_Click(object sender, RoutedEventArgs e)
    {
        SetMonitorMode(simulator: true);
    }

    private async void MonitorModeRawCanButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsAnyMonitorRecording)
        {
            MessageBox.Show(
                this,
                "Stop the active recording before switching to raw CAN replay.",
                "Active Acquisition Recording",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            SelectMonitorMode(_activeMode);
            return;
        }

        Monitor.Pause();
        Monitor.Visibility = Visibility.Collapsed;
        SimulatorMonitor.Visibility = Visibility.Collapsed;
        HideBenchView();
        HideCarView();
        CanMonitor.Visibility = Visibility.Visible;
        SelectMonitorMode(RawCanMode);
        MonitorModeStatusText.Text = "Mode: Raw CAN replay (Recorded SQLite evidence, read-only; no decoder unless you load a DBC file)";
        await CanMonitor.ActivateAsync().ConfigureAwait(true);
    }

    private bool IsAnyMonitorRecording => SimulatorMonitor.IsRecording || CarMonitor?.IsRecording == true;

    private void SetMonitorMode(bool simulator)
    {
        bool blocked = simulator ? CarMonitor?.IsRecording == true : IsAnyMonitorRecording;
        if (!blocked)
        {
            HideCarView();
        }

        HideBenchView();
        CanMonitor.Visibility = Visibility.Collapsed;
        if (blocked)
        {
            MessageBox.Show(
                this,
                "Stop the active recording before switching to another Monitor mode.",
                "Active Acquisition Recording",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            SelectMonitorMode(_activeMode);
            return;
        }

        if (simulator)
        {
            Monitor.Pause();
            Monitor.Visibility = Visibility.Collapsed;
            SimulatorMonitor.SetWorkspaceRoot(_activeWorkspace);
            SimulatorMonitor.Visibility = Visibility.Visible;
            SelectMonitorMode(SimulatorMode);
            MonitorModeStatusText.Text = "Mode: Simulator (Synthetic ELM/STN adapter — no physical serial port)";
        }
        else
        {
            SimulatorMonitor.Visibility = Visibility.Collapsed;
            Monitor.Visibility = Visibility.Visible;
            SelectMonitorMode(ReplayMode);
            MonitorModeStatusText.Text = "Mode: Replay (Recorded SQLite evidence)";
        }
    }

    private async Task OpenSimulatedSessionAsync(string workspaceRoot, string sessionId, TabItem targetTab)
    {
        if (!GuardNoActiveAcquisition("open the captured session"))
        {
            return;
        }

        bool opened = await OpenSessionCoreAsync(new SessionReference(workspaceRoot, sessionId)).ConfigureAwait(true);
        if (!opened)
        {
            return;
        }

        if (ReferenceEquals(targetTab, MonitorTab))
        {
            SetMonitorMode(simulator: false);
        }

        MainTabs.SelectedItem = targetTab;
    }

    private bool GuardNoActiveAcquisition(string actionDescription)
    {
        if (!IsAnyMonitorRecording)
        {
            return true;
        }

        MessageBox.Show(
            this,
            $"Stop the active recording before attempting to {actionDescription}.",
            "Active Acquisition Recording",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
        return false;
    }

    private void JumpToHistoryEvidenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (SensorHistoryGrid.SelectedItem is DiagnosticSensorHistoryItem item && item.AppendIndex is long idx)
        {
            NavigateToOriginalEvidence(idx);
            return;
        }

        if (SensorsGrid.SelectedItem is DiagnosticSensorCatalogRow row && row.LatestAppendIndex is long rowIdx)
        {
            NavigateToOriginalEvidence(rowIdx);
            return;
        }

        MessageBox.Show(this, "No persisted SQLite observation row exists for the selected entry.", "OpenVehicleLab", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void InspectSample(DiagnosticSensorCatalogRow channel, DiagnosticSensorHistoryItem sample)
    {
        MainTabs.SelectedItem = SensorTab;
        SensorSearchBox.Clear();
        SensorSystemFilter.SelectedIndex = 0;
        SensorAvailabilityFilter.SelectedIndex = 0;
        SensorsGrid.SelectedItem = channel;
        SensorsGrid.ScrollIntoView(channel);
        UpdateSelectedSensorHistoryAndChart(sample.ClockSegmentId);
        SensorHistoryGrid.SelectedItem = sample;
        SensorHistoryGrid.ScrollIntoView(sample);
        SensorHistoryGrid.Focus();
    }

    private void NavigateToOriginalEvidence(long appendIndex)
    {
        MainTabs.SelectedItem = EvidenceTab;
        RawEvidenceGrid.UnselectAll();
        FooterStatusText.Text = $"No raw envelope for record #{appendIndex} in this view. Check sensor history for reported samples.";
        if (RawEvidenceGrid.ItemsSource is System.Collections.IEnumerable rows)
        {
            foreach (object item in rows)
            {
                if (item is RawEvidenceRow row && row.RawAppendIndex == appendIndex)
                {
                    RawEvidenceGrid.SelectedItem = row;
                    RawEvidenceGrid.ScrollIntoView(row);
                    FooterStatusText.Text = string.Create(CultureInfo.InvariantCulture, $"Navigated to immutable raw record append_index={appendIndex}.");
                    return;
                }
            }
        }
    }

    private void RefreshResearchPanel(string? targetDtc)
    {
        IEnumerable<string> signals = _currentReport.DecodedMeasurements.Select(static m => m.SignalId);
        string sanitized = DiagnosticResearchLinkBuilder.BuildSanitizedQuery(_currentProfile, targetDtc, signals);
        ResearchQueryBox.Text = sanitized;
        ResearchLinksGrid.ItemsSource = DiagnosticResearchLinkBuilder.BuildLinks(sanitized);
        if (ResearchLinksGrid.Items.Count > 0)
        {
            ResearchLinksGrid.SelectedIndex = 0;
        }

        var sb = new StringBuilder();
        foreach (DiagnosticKnowledgeEntry k in _currentReport.DtcKnowledgeMatches)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"[Reviewed Knowledge: {k.Code}] {k.Title} ({k.ReviewStatus})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  {k.Summary}");
            foreach (string inv in k.RecommendedInvestigations)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  -> {inv}");
            }

            sb.AppendLine();
        }

        foreach (DiagnosticResearchPlan plan in _currentReport.ResearchPlans)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Offline Research Plan (target: {plan.TargetDtc ?? "sensor anomaly"}, status: {plan.ReviewStatus}):");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Query: {plan.ResearchQuery}");
            foreach (string caveat in plan.ContradictionsAndCaveats)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  Caveat: {caveat}");
            }

            sb.AppendLine();
        }

        if (_currentReport.MissingInformation.Length > 0)
        {
            AppendBullets(sb, "Missing Information & Unverified Applicability:", _currentReport.MissingInformation);
        }

        if (_currentGuidedEvaluation is not null)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Active Guided Investigation ({_currentGuidedEvaluation.DisplayCode}, ECU={_currentGuidedEvaluation.ReportingEcu ?? "(unspecified)"}):");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Template : {_currentGuidedEvaluation.FamilyTitle} ({_currentGuidedEvaluation.TemplateId})");
            sb.AppendLine(CultureInfo.InvariantCulture, $"  Raw Code : {_currentGuidedEvaluation.RawCodeHex}");
            if (_currentGuidedEvaluation.MissingMeasurements.Length > 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"  Missing  : {string.Join("; ", _currentGuidedEvaluation.MissingMeasurements.Take(4))}");
            }

            sb.AppendLine();
        }

        if (_currentReport.VehicleDefinitionValidation is { } defVal)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"Vehicle Definition Status: {defVal.ApplicabilityStatus} — {defVal.ApplicabilitySummary}");
        }

        ResearchSummaryBox.Text = sb.ToString();
    }

    private void RefreshResearchQueryButton_Click(object sender, RoutedEventArgs e)
    {
        string sanitized = DiagnosticResearchLinkBuilder.SanitizeText(ResearchQueryBox.Text);
        ResearchQueryBox.Text = sanitized;
        ResearchLinksGrid.ItemsSource = DiagnosticResearchLinkBuilder.BuildLinks(sanitized);
        if (ResearchLinksGrid.Items.Count > 0)
        {
            ResearchLinksGrid.SelectedIndex = 0;
        }
    }

    private void ResearchLinksGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        LaunchSelectedResearchLink();
    }

    private void OpenBrowserResearchButton_Click(object sender, RoutedEventArgs e)
    {
        LaunchSelectedResearchLink();
    }

    private void LaunchSelectedResearchLink()
    {
        if (ResearchLinksGrid.SelectedItem is not DiagnosticResearchLink link)
        {
            return;
        }

        if (!DiagnosticResearchLinkBuilder.TryValidateLaunchUrl(link.Url, out Uri? uri) || uri is null)
        {
            ShowError("Blocked External Link", "Only validated HTTPS research links can be opened.");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            FooterStatusText.Text = $"Opened external research URL: {uri.Host}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowError("Could Not Launch Browser", ex.Message);
        }
    }

    private void SaveResearchNoteButton_Click(object sender, RoutedEventArgs e)
    {
        string title = NoteTitleBox.Text.Trim();
        string finding = NoteFindingBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(finding))
        {
            ShowError("Incomplete Research Note", "Provide a source title or finding summary before saving.");
            return;
        }

        string url = NoteUrlBox.Text.Trim();
        if (!string.IsNullOrWhiteSpace(url) && !DiagnosticResearchLinkBuilder.TryValidateLaunchUrl(url, out _))
        {
            ShowError("Invalid Source URL", "Optional source URL must use https://.");
            return;
        }

        string? selectedDtc = (FaultCodesGrid.SelectedItem as FaultCodeRow)?.DisplayCode;
        string vehicleSummary = _currentProfile == VehicleApplicabilityProfile.Unknown
            ? "Unknown vehicle"
            : string.Join(' ', new[] { _currentProfile.ModelYear?.ToString(CultureInfo.InvariantCulture), _currentProfile.Manufacturer, _currentProfile.Model, _currentProfile.Engine, _currentProfile.Market }.Where(static s => !string.IsNullOrWhiteSpace(s)));

        var note = new LocalResearchNote(
            Guid.NewGuid().ToString("N")[..12],
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            selectedDtc,
            vehicleSummary,
            _currentReport.SessionId,
            title.Length == 0 ? "Untitled Note" : title,
            url,
            finding,
            NoteBodyBox.Text.Trim());

        ContextStorageOperationResult<IReadOnlyList<LocalResearchNote>> saveResult = DesktopContextStorageCoordinator.Execute(
            "Local Research Notes",
            _noteStore.FilePath,
            () => _noteStore.SaveNote(note));
        if (!saveResult.Succeeded)
        {
            _notesLoadWarning = $"{saveResult.ErrorTitle}: {saveResult.UserMessage}";
            NotesPathText.Text = $"SAVE ERROR ({saveResult.ErrorKind}): {saveResult.UserMessage}";
            ShowError(saveResult.ErrorTitle!, saveResult.UserMessage!);
            return;
        }

        _notesLoadWarning = null;
        NotesPathText.Text = $"Local JSON store: {_noteStore.FilePath}";
        ResearchNotesGrid.ItemsSource = saveResult.Value ?? Array.Empty<LocalResearchNote>();
        NoteTitleBox.Clear();
        NoteUrlBox.Clear();
        NoteFindingBox.Clear();
        NoteBodyBox.Clear();
        FooterStatusText.Text = $"Saved unreviewed local research note '{note.SourceTitle}' to {_noteStore.FilePath}.";
    }

    private void DeleteResearchNoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (ResearchNotesGrid.SelectedItem is not LocalResearchNote selected)
        {
            return;
        }

        ContextStorageOperationResult<IReadOnlyList<LocalResearchNote>> deleteResult = DesktopContextStorageCoordinator.Execute(
            "Local Research Notes",
            _noteStore.FilePath,
            () => _noteStore.DeleteNote(selected.Id));
        if (!deleteResult.Succeeded)
        {
            _notesLoadWarning = $"{deleteResult.ErrorTitle}: {deleteResult.UserMessage}";
            NotesPathText.Text = $"DELETE ERROR ({deleteResult.ErrorKind}): {deleteResult.UserMessage}";
            ShowError(deleteResult.ErrorTitle!, deleteResult.UserMessage!);
            return;
        }

        _notesLoadWarning = null;
        NotesPathText.Text = $"Local JSON store: {_noteStore.FilePath}";
        ResearchNotesGrid.ItemsSource = deleteResult.Value ?? Array.Empty<LocalResearchNote>();
        FooterStatusText.Text = $"Deleted local research note '{selected.SourceTitle}'.";
    }

    private void ResearchNotesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ResearchNotesGrid.SelectedItem is not LocalResearchNote selected)
        {
            return;
        }

        NoteTitleBox.Text = selected.SourceTitle;
        NoteUrlBox.Text = selected.SourceUrl;
        NoteFindingBox.Text = selected.FindingSummary;
        NoteBodyBox.Text = selected.Notes;
    }

    private void ReloadResearchNotesGrid()
    {
        ContextStorageOperationResult<IReadOnlyList<LocalResearchNote>> loadResult = DesktopContextStorageCoordinator.Execute(
            "Local Research Notes",
            _noteStore.FilePath,
            () => _noteStore.LoadAll());
        if (!loadResult.Succeeded)
        {
            _notesLoadWarning = $"{loadResult.ErrorTitle}: {loadResult.UserMessage}";
            ResearchNotesGrid.ItemsSource = Array.Empty<LocalResearchNote>();
            NotesPathText.Text = $"LOAD ERROR ({loadResult.ErrorKind}): {loadResult.UserMessage}";
            FooterStatusText.Text = _notesLoadWarning;
            return;
        }

        _notesLoadWarning = null;
        NotesPathText.Text = $"Local JSON store: {_noteStore.FilePath}";
        ResearchNotesGrid.ItemsSource = loadResult.Value ?? Array.Empty<LocalResearchNote>();
    }

    private void RenderEvidenceTab(
        DiagnosticInvestigationReport report,
        SessionInspectionSnapshot? snapshot)
    {
        var headerSb = new StringBuilder();
        headerSb.AppendLine(CultureInfo.InvariantCulture, $"Session ID        : {report.SessionId ?? "(none — manual investigation only)"}");
        headerSb.AppendLine(CultureInfo.InvariantCulture, $"Acquisition       : {report.AcquisitionSummary ?? "N/A"}");
        headerSb.AppendLine(CultureInfo.InvariantCulture, $"Evidence Digest   : {report.EvidenceDigest ?? "(none)"}");
        headerSb.AppendLine(CultureInfo.InvariantCulture, $"Completeness      : {(snapshot is null ? "N/A" : $"{snapshot.Completeness} ({string.Join(", ", snapshot.CompletenessReasons.DefaultIfEmpty("none"))})")}");
        headerSb.AppendLine(CultureInfo.InvariantCulture, $"Analysis Coverage : {(report.IsPartialAnalysis ? $"PARTIAL — {report.PartialAnalysisReason}" : "Complete within bounded replay window")}");
        headerSb.Append(CultureInfo.InvariantCulture, $"Summary Counts    : {report.QueryOutcomes.Length} query outcomes | {report.ObservedRawResponses.Length} raw envelopes | {report.TotalPersistedSampleCount} imported samples | {report.LossGapAppendIndices.Length} loss gaps");
        EvidenceHeaderSummaryBox.Text = headerSb.ToString();

        CapabilitiesGrid.ItemsSource = report.CapabilitySummaries
            .Select(c => new CapabilityRow(
                c.SourceEcu,
                string.Create(CultureInfo.InvariantCulture, $"0x{c.ServiceId:X2}"),
                c.DiscoveryStatus,
                c.SupportedParameters.Length == 0 ? "-" : string.Join(", ", c.SupportedParameters.Select(static p => string.Create(CultureInfo.InvariantCulture, $"0x{p:X2}"))),
                c.SupportedUndecodedParameters.Length == 0 ? "-" : string.Join(", ", c.SupportedUndecodedParameters.Select(static p => string.Create(CultureInfo.InvariantCulture, $"0x{p:X2}")))))
            .ToList();

        var notesSb = new StringBuilder();
        if (report.CapabilityConflicts.Length > 0)
        {
            notesSb.AppendLine("Capability Conflicts:");
            foreach (ObdCapabilityConflict conflict in report.CapabilityConflicts)
            {
                notesSb.AppendLine(CultureInfo.InvariantCulture, $"  - {conflict.Description}");
            }

            notesSb.AppendLine();
        }

        if (report.MalformedResponses.Length > 0)
        {
            AppendBullets(notesSb, "Malformed / Unrelated / Excluded Records:", report.MalformedResponses);
        }

        AppendBullets(notesSb, "Missing Evidence:", report.MissingInformation);
        AppendBullets(notesSb, "Explicit Limitations:", report.ExplicitLimitations);
        EvidenceQualityNotesBox.Text = notesSb.ToString();

        RawEvidenceGrid.ItemsSource = report.ObservedRawResponses
            .Select(r => new RawEvidenceRow(
                r.EvidenceReference?.AppendIndex,
                r.EvidenceReference?.AppendIndex?.ToString(CultureInfo.InvariantCulture) ?? "-",
                r.EvidenceReference?.ClockSegmentId?.ToString(CultureInfo.InvariantCulture) ?? "-",
                r.EvidenceReference?.TimestampTicks?.ToString(CultureInfo.InvariantCulture) ?? "-",
                r.EvidenceReference?.SourceSequence?.ToString(CultureInfo.InvariantCulture) ?? "-",
                r.SourceEcu ?? "(unknown)",
                r.EcuVerification.ToString(),
                string.Create(CultureInfo.InvariantCulture, $"0x{r.ServiceId:X2}"),
                r.PayloadKind.ToString(),
                string.IsNullOrWhiteSpace(r.RawHex) ? "-" : r.RawHex,
                r.Note ?? string.Empty))
            .ToList();
    }

    private void SelectFaultCode(string code)
    {
        if (FaultCodesGrid.ItemsSource is IEnumerable<FaultCodeRow> rows)
        {
            FaultCodeRow? match = rows.FirstOrDefault(r => string.Equals(r.DisplayCode, code, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                FaultCodesGrid.SelectedItem = match;
                FaultCodesGrid.ScrollIntoView(match);
            }
        }
    }

    private void LoadVehicleProfileIntoForm(VehicleApplicabilityProfile p)
    {
        _currentProfile = p;
        VehicleManufacturerBox.Text = p.Manufacturer ?? string.Empty;
        VehicleModelBox.Text = p.Model ?? string.Empty;
        VehicleYearBox.Text = p.ModelYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        VehicleMarketBox.Text = p.Market ?? string.Empty;
        VehicleEngineBox.Text = p.Engine ?? string.Empty;
        VehicleTransmissionBox.Text = p.Transmission ?? string.Empty;
        VehicleEcuBox.Text = p.EcuIdentity ?? string.Empty;
        VehicleProtocolBox.Text = p.DiagnosticProtocol ?? string.Empty;
        VehicleVerifiedCheck.IsChecked = p.IsVerified;
    }

    private VehicleApplicabilityProfile BuildProfileFromForm()
    {
        int? year = int.TryParse(VehicleYearBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedYear)
            ? parsedYear
            : null;
        string? make = OptionalText(VehicleManufacturerBox.Text);
        string? model = OptionalText(VehicleModelBox.Text);
        if (make is null && model is null && year is null)
        {
            return VehicleApplicabilityProfile.Unknown;
        }

        string safeId = CarKnowledge.Match(make, model, year)?.Car!.Id ?? string.Concat($"{make ?? "vehicle"}-{model ?? "unknown"}-{year?.ToString(CultureInfo.InvariantCulture) ?? "na"}"
            .ToLowerInvariant()
            .Select(static ch => char.IsLetterOrDigit(ch) ? ch : '-'));

        return new VehicleApplicabilityProfile(
            profileId: safeId,
            profileVersion: "1.0",
            manufacturer: make,
            model: model,
            modelYear: year,
            market: OptionalText(VehicleMarketBox.Text),
            engine: OptionalText(VehicleEngineBox.Text),
            transmission: OptionalText(VehicleTransmissionBox.Text),
            ecuIdentity: OptionalText(VehicleEcuBox.Text),
            calibration: null,
            diagnosticProtocol: OptionalText(VehicleProtocolBox.Text),
            isVerified: VehicleVerifiedCheck.IsChecked == true);
    }

    private void RefreshVehicleDefinitionStatusUi(VehicleDefinitionValidationResult? explicitResult = null)
    {
        VehicleDefinitionPack? pack = _activeVehicleDefinition;
        VehicleDefinitionValidationResult? result = explicitResult
            ?? (pack is not null ? VehicleDefinitionEvaluator.Evaluate(pack, _currentProfile) : null);

        if (result is null)
        {
            VehicleDefStatusBorder.SetResourceReference(Border.BackgroundProperty, "Surface");
            VehicleDefStatusBorder.SetResourceReference(Border.BorderBrushProperty, "Line");
            VehicleDefStatusText.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
            VehicleDefStatusText.Text = "No local vehicle definition pack loaded.";
            VehicleDefValidationText.Text = "Standardized SAE J1979 OBD-II PIDs remain active without a vehicle pack. Load a JSON pack to decode UDS 0x22 DIDs.";
            VehicleDefinitionSignalsGrid.ItemsSource = Array.Empty<VehicleSignalDefinitionGridRow>();
            return;
        }

        bool allowed = result.IsValid && VehicleDefinitionEvaluator.AllowsDecoding(result.ApplicabilityStatus);
        VehicleDefStatusBorder.SetResourceReference(Border.BackgroundProperty, allowed ? "GoodSoft" : "CautionSoft");
        VehicleDefStatusBorder.SetResourceReference(Border.BorderBrushProperty, allowed ? "GoodLine" : "CautionLine");
        VehicleDefStatusText.SetResourceReference(TextBlock.ForegroundProperty, allowed ? "Good" : "Caution");
        VehicleDefStatusText.Text = $"{result.ApplicabilityStatus}: {result.ApplicabilitySummary}";

        var msgs = new List<string>();
        msgs.AddRange(result.Errors.Select(static e => "ERROR: " + e));
        msgs.AddRange(result.Warnings);
        VehicleDefValidationText.Text = msgs.Count > 0 ? string.Join(" | ", msgs) : "Structural, numeric, and example checks passed.";

        VehicleDefinitionSignalsGrid.ItemsSource = (result.Pack?.Signals ?? [])
            .Select(static s => new VehicleSignalDefinitionGridRow(
                s.SignalId,
                s.DisplayName,
                string.Create(CultureInfo.InvariantCulture, $"0x{s.ServiceId:X2} / 0x{s.DataIdentifier:X4}"),
                string.Create(CultureInfo.InvariantCulture, $"byte[{s.ByteOffset}..{s.ByteOffset + s.ByteLength}) {(s.IsSigned ? "Signed" : "Unsigned")} {s.ByteOrder}"),
                string.Create(CultureInfo.InvariantCulture, $"*{s.Scale:G} + {s.Offset:G}"),
                s.Unit,
                s.VerificationStatus.ToString(),
                s.SourceReference))
            .ToList();
    }

    private void ClearGuidedInvestigationUi()
    {
        _currentGuidedEvaluation = null;
        _guidedRows = [];
        GuidedHeaderSummaryText.Text = "Select a DTC to start guided investigation.";
        GuidedHypothesesGrid.ItemsSource = Array.Empty<GuidedHypothesisGridRow>();
        GuidedEvidenceDetailText.Text = string.Empty;
        GuidedConclusionBox.Text = string.Empty;
        GuidedSaveStatusText.Text = $"Local investigation store: {_guidedStore.FilePath}";
    }

    private void RefreshGuidedInvestigationUi(FaultCodeRow row)
    {
        GuidedInvestigationEvaluation eval = GuidedInvestigationEvaluator.Evaluate(row.Code, _currentReport);
        _currentGuidedEvaluation = eval;

        ContextStorageOperationResult<GuidedInvestigationRecord?> guidedLoadResult = DesktopContextStorageCoordinator.Execute(
            "Local Guided Investigation",
            _guidedStore.FilePath,
            () => _guidedStore.FindMatch(
                row.DisplayCode,
                row.SourceEcu,
                _currentReport.SessionId ?? "(manual-session)",
                _currentProfile.ProfileId));
        GuidedInvestigationRecord? saved = guidedLoadResult.Succeeded ? guidedLoadResult.Value : null;
        if (!guidedLoadResult.Succeeded)
        {
            _guidedLoadWarning = $"{guidedLoadResult.ErrorTitle}: {guidedLoadResult.UserMessage}";
            FooterStatusText.Text = _guidedLoadWarning;
        }
        else
        {
            _guidedLoadWarning = null;
        }

        _guidedRows = eval.Hypotheses
            .Select(h =>
            {
                GuidedHypothesisResultEntry? prior = saved?.Hypotheses
                    .FirstOrDefault(p => string.Equals(p.HypothesisId, h.HypothesisId, StringComparison.Ordinal));
                var parts = new List<string>();
                if (h.ObservedSupportingEvidence.Length > 0)
                {
                    parts.Add($"Support: {string.Join("; ", h.ObservedSupportingEvidence)}");
                }

                if (h.ObservedContradictingEvidence.Length > 0)
                {
                    parts.Add($"Contradict: {string.Join("; ", h.ObservedContradictingEvidence)}");
                }

                if (h.MissingEvidence.Length > 0)
                {
                    parts.Add($"Missing: {string.Join("; ", h.MissingEvidence)}");
                }

                return new GuidedHypothesisGridRow
                {
                    HypothesisId = h.HypothesisId,
                    Title = h.Title,
                    Mechanism = h.FaultMechanism,
                    EvidenceSummary = parts.Count > 0 ? string.Join(" | ", parts) : "Not yet assessed",
                    ExternalTests = string.Join("; ", h.ExternalTests),
                    Status = prior?.Status ?? h.SuggestedStatus,
                    UserNote = prior?.UserNote ?? string.Empty,
                };
            })
            .ToList();

        GuidedHypothesesGrid.ItemsSource = _guidedRows;
        GuidedHeaderSummaryText.Text =
            $"{eval.FamilyTitle} • Available: {eval.AvailableMeasurements.Length} | Missing: {eval.MissingMeasurements.Length} | External Checks: {eval.ExternalChecksRequired.Length}";

        var detailSb = new StringBuilder();
        detailSb.AppendLine(CultureInfo.InvariantCulture, $"Reported Condition : {eval.ReportedCondition}");
        AppendBullets(detailSb, "Available Measurements In Session:", eval.AvailableMeasurements);
        AppendBullets(detailSb, "Missing Scan Measurements:", eval.MissingMeasurements);
        AppendBullets(detailSb, "Required External / Front-Door Checks:", eval.ExternalChecksRequired);
        if (eval.FreezeFrameSummaries.Length > 0)
        {
            AppendBullets(detailSb, "Freeze-Frame Snapshots:", eval.FreezeFrameSummaries);
        }

        detailSb.AppendLine("Technical References:");
        foreach (DiagnosticSourceReference src in eval.TechnicalReferences)
        {
            detailSb.AppendLine(CultureInfo.InvariantCulture, $"  - {src.Publisher}: {src.Title} ({src.SupportedClaim})");
        }

        GuidedEvidenceDetailText.Text = detailSb.ToString();
        GuidedRelatedSessionsBox.Text = saved?.RelatedSessionIds is { Count: > 0 }
            ? string.Join(", ", saved.RelatedSessionIds)
            : (_currentReport.SessionId ?? string.Empty);
        GuidedConclusionBox.Text = saved is not null && !string.IsNullOrWhiteSpace(saved.ConclusionNote)
            ? saved.ConclusionNote
            : eval.CurrentConclusionSummary;
        GuidedSaveStatusText.Text = guidedLoadResult.Succeeded
            ? (saved is not null
                ? $"Restored saved investigation rev #{saved.Revision} ({saved.SavedUtc}) for {saved.FaultCode} / {saved.ReportingEcu} / {saved.VehicleProfileId}."
                : $"Not yet saved locally ({_guidedStore.FilePath}).")
            : $"LOAD ERROR ({guidedLoadResult.ErrorKind}): {guidedLoadResult.UserMessage}";
    }

    private void SaveGuidedInvestigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (FaultCodesGrid.SelectedItem is not FaultCodeRow row || _currentGuidedEvaluation is null)
        {
            ShowError("No DTC Selected", "Select a reported or manual DTC before saving an investigation.");
            return;
        }

        long[] appendIndices = _currentGuidedEvaluation.LinkedEvidenceReferences
            .Where(static r => r.AppendIndex.HasValue)
            .Select(static r => r.AppendIndex!.Value)
            .Distinct()
            .ToArray();

        string[] relatedSessions = GuidedRelatedSessionsBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        string knowVer = row.Knowledge?.KnowledgeVersion ?? "unmapped";
        string defVer = _activeVehicleDefinition is null
            ? "none"
            : $"{_activeVehicleDefinition.DefinitionId}@{_activeVehicleDefinition.DefinitionVersion}";
        string vehicleSummary = _currentProfile == VehicleApplicabilityProfile.Unknown
            ? "Unknown vehicle"
            : string.Join(' ', new[] { _currentProfile.ModelYear?.ToString(CultureInfo.InvariantCulture), _currentProfile.Manufacturer, _currentProfile.Model, _currentProfile.Engine, _currentProfile.Market }.Where(static s => !string.IsNullOrWhiteSpace(s)));

        GuidedHypothesisResultEntry[] entries = _guidedRows
            .Select(r => new GuidedHypothesisResultEntry(r.HypothesisId, r.Title, r.Status, r.UserNote?.Trim() ?? string.Empty))
            .ToArray();

        var record = new GuidedInvestigationRecord(
            GuidedInvestigationRecord.SupportedFormatVersion,
            row.DisplayCode,
            row.SourceEcu,
            _currentReport.SessionId ?? "(manual-session)",
            _currentProfile.ProfileId,
            vehicleSummary,
            knowVer,
            defVer,
            appendIndices,
            entries,
            GuidedConclusionBox.Text.Trim(),
            Revision: 1,
            SavedUtc: string.Empty,
            RelatedSessionIds: relatedSessions);

        ContextStorageOperationResult<GuidedInvestigationRecord> saveResult = DesktopContextStorageCoordinator.Execute(
            "Local Guided Investigation",
            _guidedStore.FilePath,
            () => _guidedStore.Save(record));
        if (!saveResult.Succeeded || saveResult.Value is null)
        {
            _guidedLoadWarning = $"{saveResult.ErrorTitle}: {saveResult.UserMessage}";
            GuidedSaveStatusText.Text = $"SAVE ERROR ({saveResult.ErrorKind}): {saveResult.UserMessage}";
            ShowError(saveResult.ErrorTitle!, saveResult.UserMessage!);
            return;
        }

        _guidedLoadWarning = null;
        GuidedInvestigationRecord saved = saveResult.Value;
        GuidedSaveStatusText.Text = $"Saved investigation rev #{saved.Revision} ({saved.SavedUtc}) -> {_guidedStore.FilePath}";
        FooterStatusText.Text = $"Saved guided investigation for {saved.FaultCode} (rev #{saved.Revision}).";
    }

    private async void ApplySampleWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (!int.TryParse(SampleWindowOffsetBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset) || offset < 0)
        {
            ShowError("Invalid Sample Offset", "Sample window offset must be a non-negative integer (0 or greater).");
            return;
        }

        if (!int.TryParse(SampleWindowCountBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int count)
            || count < 1
            || count > DiagnosticSessionReplay.MaxImportedMeasurements)
        {
            ShowError("Invalid Sample Count", $"Sample window count must be between 1 and {DiagnosticSessionReplay.MaxImportedMeasurements}.");
            return;
        }

        _sampleWindow = new DiagnosticReplayWindow(offset, count);
        await ReinvestigateCurrentAsync();
        FooterStatusText.Text = $"Applied replay sample window [{offset}..{offset + count}) cleanly (complete SQLite evidence unchanged).";
    }

    private void InitializeHistoryControls()
    {
        ReferenceCategoryCombo.ItemsSource = Enum.GetValues<ReferenceRecordingCategory>();
        ReferenceCategoryCombo.SelectedItem = ReferenceRecordingCategory.GeneralReference;

        HistoryEventKindCombo.ItemsSource = new[]
        {
            VehicleHistoryEntryKind.MaintenanceEvent,
            VehicleHistoryEntryKind.RepairEvent,
            VehicleHistoryEntryKind.UserNote,
            VehicleHistoryEntryKind.FaultObservation,
        };
        HistoryEventKindCombo.SelectedIndex = 0;
    }

    internal void RefreshHistoryAndCompareUi()
    {
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> loadResult = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.LoadForVehicle(_currentProfile.ProfileId));
        IReadOnlyList<VehicleHistoryEntry> entries;
        if (!loadResult.Succeeded)
        {
            _historyLoadWarning = $"{loadResult.ErrorTitle}: {loadResult.UserMessage}";
            entries = Array.Empty<VehicleHistoryEntry>();
            FooterStatusText.Text = _historyLoadWarning;
        }
        else
        {
            _historyLoadWarning = null;
            entries = loadResult.Value ?? Array.Empty<VehicleHistoryEntry>();
        }
        VehicleHistoryGrid.ItemsSource = entries.Select(static e => new VehicleHistoryGridRow(
            e.EntryId,
            e.EntryKind.ToString(),
            string.IsNullOrWhiteSpace(e.RecordedTimestampUtc) ? "-" : e.RecordedTimestampUtc,
            string.IsNullOrWhiteSpace(e.UserEventDate) ? "(unknown)" : e.UserEventDate,
            string.IsNullOrWhiteSpace(e.SessionId)
                ? "-"
                : (string.IsNullOrWhiteSpace(e.WorkspaceRoot) ? $"{e.SessionId} [AMBIGUOUS legacy]" : e.SessionId),
            e.EntryKind == VehicleHistoryEntryKind.ReferenceRecording || e.ReferenceCategory != ReferenceRecordingCategory.None
                ? $"{e.ReferenceTier} / {e.ReferenceCategory}{(e.IsUserDesignatedHealthy ? ", marked healthy" : string.Empty)}"
                : e.IsUserDesignatedHealthy ? "Marked healthy by you" : "-",
            e.Title,
            string.IsNullOrWhiteSpace(e.OperatingConditions) ? "-" : e.OperatingConditions,
            e.AssociatedDtcs.IsDefaultOrEmpty ? "-" : string.Join(", ", e.AssociatedDtcs),
            e.EntrySource,
            string.IsNullOrWhiteSpace(e.WorkspaceRoot) ? null : SessionReference.NormalizeWorkspaceRoot(e.WorkspaceRoot),
            e.SessionId)).ToList();

        var availableSessions = new List<SessionReference>();
        var seenSessions = new HashSet<SessionReference>(SessionReference.IdentityComparer);

        if (!string.IsNullOrWhiteSpace(_activeWorkspace))
        {
            foreach (SessionReference wsRef in DesktopSessionService.ListSessionReferences(_activeWorkspace))
            {
                if (seenSessions.Add(wsRef))
                {
                    availableSessions.Add(wsRef);
                }
            }
        }

        if (_activeSessionReference is { IsLegacyAmbiguous: false } activeRef)
        {
            SessionReference cleanActive = activeRef with { DisplayLabel = null };
            if (seenSessions.Add(cleanActive))
            {
                availableSessions.Add(cleanActive);
            }
        }

        foreach (VehicleHistoryEntry h in entries)
        {
            if (string.IsNullOrWhiteSpace(h.SessionId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(h.WorkspaceRoot))
            {
                SessionReference legacyRef = SessionReference.CreateLegacyAmbiguous(
                    h.SessionId,
                    h.EvidenceDigest,
                    displayLabel: "[AMBIGUOUS legacy]");
                if (seenSessions.Add(legacyRef))
                {
                    availableSessions.Add(legacyRef);
                }

                continue;
            }

            if (!SessionReference.IsValidSessionId(h.SessionId))
            {
                continue;
            }

            var histRef = new SessionReference(h.WorkspaceRoot, h.SessionId, h.EvidenceDigest);
            if (seenSessions.Add(histRef))
            {
                availableSessions.Add(histRef);
            }
        }

        SessionReference? prevA = CompareSessionASelector.SelectedItem as SessionReference;
        SessionReference? prevB = CompareSessionBSelector.SelectedItem as SessionReference;
        string? prevSignal = CompareSessionsSignalSelector.SelectedItem as string;

        string[] measuredSignals = _allSensorRows
            .Where(static r => r.AvailabilityState == DiagnosticSensorAvailabilityState.SupportedDecoded && r.ObservationCount > 0)
            .Select(static r => r.SignalId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static s => s, StringComparer.Ordinal)
            .ToArray();

        _suppressCompareChange = true;
        try
        {
            CompareSessionASelector.ItemsSource = availableSessions;
            CompareSessionBSelector.ItemsSource = availableSessions;

            if (availableSessions.Count > 0)
            {
                CompareSessionASelector.SelectedItem = FindMatchingSessionReference(availableSessions, prevA)
                    ?? FindMatchingSessionReference(availableSessions, _activeSessionReference)
                    ?? availableSessions[0];

                CompareSessionBSelector.SelectedItem = FindMatchingSessionReference(availableSessions, prevB)
                    ?? (availableSessions.Count > 1 ? availableSessions[1] : availableSessions[0]);
            }
            else
            {
                CompareSessionASelector.SelectedItem = null;
                CompareSessionBSelector.SelectedItem = null;
            }

            CompareSessionsSignalSelector.ItemsSource = measuredSignals;
            if (measuredSignals.Length > 0)
            {
                CompareSessionsSignalSelector.SelectedItem = prevSignal is not null && measuredSignals.Contains(prevSignal, StringComparer.Ordinal)
                    ? prevSignal
                    : measuredSignals[0];
            }
            else
            {
                CompareSessionsSignalSelector.SelectedItem = null;
            }
        }
        finally
        {
            _suppressCompareChange = false;
        }

        SyncComparisonSelectionFromUiAndInvalidateIfChanged();
        ShowBaselineState(entries);
    }

    internal void AssociateCurrentSessionWithVehicleHistory()
    {
        AssociateSessionHistoryButton_Click(this, new RoutedEventArgs());
    }

    private void AssociateSessionHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_loadedSession is null || string.IsNullOrWhiteSpace(_currentReport.SessionId))
        {
            ShowError("No Active Session", "Open a SQLite session or run a demo recording first before associating it with a vehicle.");
            return;
        }

        string normalizedWorkspace = SessionReference.NormalizeWorkspaceRoot(_loadedSession.WorkspaceRoot);
        string sessionId = _currentReport.SessionId;
        ReferenceRecordingCategory refCat = ReferenceCategoryCombo.SelectedItem is ReferenceRecordingCategory cat
            ? cat
            : ReferenceRecordingCategory.None;
        VehicleHistoryEntryKind kind = refCat != ReferenceRecordingCategory.None
            ? VehicleHistoryEntryKind.ReferenceRecording
            : (_currentReport.AcquisitionSummary?.Contains("FileImport", StringComparison.Ordinal) == true
                ? VehicleHistoryEntryKind.ImportedRecording
                : VehicleHistoryEntryKind.DiagnosticRecording);

        string cond = ReferenceConditionsBox.Text.Trim();
        string vehicleSummary = BuildVehicleSummaryText();
        string title = refCat == ReferenceRecordingCategory.None
            ? $"Session '{sessionId}'"
            : $"Reference ({refCat}): '{sessionId}'";
        string[] dtcs = _currentReport.ReportedDtcs.Select(static d => d.DisplayCode).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        var entry = new VehicleHistoryEntry(
            EntryId: SessionReference.CreateHistoryAssociationEntryId(normalizedWorkspace, sessionId),
            VehicleHistoryEntry.SupportedFormatVersion,
            _currentProfile.ProfileId,
            vehicleSummary,
            kind,
            _currentReport.AcquisitionSummary?.Contains("FileImport", StringComparison.Ordinal) == true ? "FileImport (Unverified)" : "SQLite Session",
            RecordedTimestampUtc: _loadedSession.Snapshot?.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            UserEventDate: null,
            title,
            Notes: string.Empty,
            sessionId,
            normalizedWorkspace,
            _currentReport.EvidenceDigest,
            refCat,
            ReferenceValidationTier.UserDesignated,
            string.IsNullOrWhiteSpace(cond) ? null : cond,
            [.. dtcs],
            CreatedUtc: string.Empty);

        ContextStorageOperationResult<VehicleHistoryEntry> upsertResult = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.Upsert(entry with
            {
                IsUserDesignatedHealthy = HealthyDesignation.IsMarked(_historyStore, _loadedSession, entry.VehicleProfileId),
                GarageSlotId = Baseline.Slot.SlotId ?? _historyStore.LoadAll().FirstOrDefault(e => e.EntryId == entry.EntryId)?.GarageSlotId,
            }));
        if (!upsertResult.Succeeded)
        {
            _historyLoadWarning = $"{upsertResult.ErrorTitle}: {upsertResult.UserMessage}";
            ShowError(upsertResult.ErrorTitle!, upsertResult.UserMessage!);
            return;
        }

        _historyLoadWarning = null;
        RefreshHistoryAndCompareUi();
        FooterStatusText.Text = $"Associated '{sessionId}' @ '{normalizedWorkspace}' with vehicle '{_currentProfile.ProfileId}' (tier: UserDesignated).";
    }

    private async void OpenHistorySessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (VehicleHistoryGrid.SelectedItem is not VehicleHistoryGridRow row || string.IsNullOrWhiteSpace(row.SessionId))
        {
            ShowError("No Session Entry Selected", "Select a vehicle history entry backed by a SQLite session.");
            return;
        }

        SessionReference target = string.IsNullOrWhiteSpace(row.WorkspaceRoot)
            ? SessionReference.CreateLegacyAmbiguous(row.SessionId, displayLabel: "[AMBIGUOUS legacy]")
            : new SessionReference(row.WorkspaceRoot, row.SessionId);

        SessionResolutionResult resolution = ResolveSessionReference(target);
        if (!resolution.IsResolved || resolution.ResolvedReference is null)
        {
            ShowError("Cannot Open History Session", FormatResolutionError("History Entry", resolution));
            return;
        }

        await OpenSessionCoreAsync(resolution.ResolvedReference).ConfigureAwait(true);
    }

    private void DeleteHistoryEntryButton_Click(object sender, RoutedEventArgs e)
    {
        if (VehicleHistoryGrid.SelectedItem is not VehicleHistoryGridRow row)
        {
            return;
        }

        ContextStorageOperationResult<bool> deleteResult = DesktopContextStorageCoordinator.ExecuteAction(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.Delete(row.EntryId));
        if (!deleteResult.Succeeded)
        {
            _historyLoadWarning = $"{deleteResult.ErrorTitle}: {deleteResult.UserMessage}";
            ShowError(deleteResult.ErrorTitle!, deleteResult.UserMessage!);
            return;
        }

        _historyLoadWarning = null;
        RefreshHistoryAndCompareUi();
        FooterStatusText.Text = $"Deleted local vehicle history entry '{row.Title}'.";
    }

    private void AddHistoryEventButton_Click(object sender, RoutedEventArgs e)
    {
        string title = HistoryEventTitleBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            ShowError("Missing Event Title", "Enter a brief description of the maintenance, repair, or note.");
            return;
        }

        VehicleHistoryEntryKind kind = HistoryEventKindCombo.SelectedItem is VehicleHistoryEntryKind k
            ? k
            : VehicleHistoryEntryKind.UserNote;
        string? userDate = OptionalText(HistoryEventDateBox.Text);
        string[] dtcs = HistoryEventDtcsBox.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(static s => s.ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var entry = new VehicleHistoryEntry(
            EntryId: string.Empty,
            VehicleHistoryEntry.SupportedFormatVersion,
            _currentProfile.ProfileId,
            BuildVehicleSummaryText(),
            kind,
            "User Entry (unverified)",
            RecordedTimestampUtc: null,
            UserEventDate: userDate,
            title,
            Notes: string.Empty,
            _currentReport.SessionId,
            _activeWorkspace,
            _currentReport.EvidenceDigest,
            ReferenceRecordingCategory.None,
            ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            [.. dtcs],
            CreatedUtc: string.Empty);

        ContextStorageOperationResult<VehicleHistoryEntry> upsertResult = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.Upsert(entry));
        if (!upsertResult.Succeeded)
        {
            _historyLoadWarning = $"{upsertResult.ErrorTitle}: {upsertResult.UserMessage}";
            ShowError(upsertResult.ErrorTitle!, upsertResult.UserMessage!);
            return;
        }

        _historyLoadWarning = null;
        HistoryEventTitleBox.Clear();
        HistoryEventDtcsBox.Clear();
        RefreshHistoryAndCompareUi();
        FooterStatusText.Text = $"Logged {kind} entry '{title}' for '{_currentProfile.ProfileId}'.";
    }

    private async void RefreshRecurrenceButton_Click(object sender, RoutedEventArgs e)
    {
        await AnalyzeFaultRecurrenceAsync().ConfigureAwait(true);
    }

    internal async Task<RecurrenceBatchResult> AnalyzeFaultRecurrenceAsync()
    {
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> loadResult = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.LoadForVehicle(_currentProfile.ProfileId));
        if (!loadResult.Succeeded)
        {
            _historyLoadWarning = $"{loadResult.ErrorTitle}: {loadResult.UserMessage}";
            FaultRecurrenceGrid.ItemsSource = Array.Empty<FaultRecurrenceSummary>();
            ShowError(loadResult.ErrorTitle!, loadResult.UserMessage!);
            return new RecurrenceBatchResult([], [], [_historyLoadWarning], 0, 0);
        }

        _historyLoadWarning = null;
        IReadOnlyList<VehicleHistoryEntry> entries = loadResult.Value ?? Array.Empty<VehicleHistoryEntry>();
        RecurrenceBatchResult batch = await RecurrenceBatchRunner
            .RunAsync(
                entries,
                _currentProfile,
                _activeVehicleDefinition,
                fallbackCurrentSession: _loadedSession,
                openSessionAsync: SessionOpenerOverride,
                cancellationToken: _windowShutdownCts.Token)
            .ConfigureAwait(true);

        if (_disposed || _isClosed || _isShuttingDown)
        {
            return batch;
        }

        FaultRecurrenceGrid.ItemsSource = batch.Summaries;
        FooterStatusText.Text = batch.HasWarnings
            ? $"Analyzed cross-session fault recurrence across {batch.LoadedSessionCount} of {batch.TotalDistinctSessionCount} distinct workspace session(s). Warnings ({batch.SkippedWarnings.Length}): {string.Join(" | ", batch.SkippedWarnings)}"
            : $"Analyzed cross-session fault recurrence across {batch.LoadedSessionCount} local session(s).";
        return batch;
    }

    private void CompareSessionSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressCompareChange)
        {
            return;
        }

        SyncComparisonSelectionFromUiAndInvalidateIfChanged();
    }

    private void SyncComparisonSelectionFromUiAndInvalidateIfChanged()
    {
        var selectedA = CompareSessionASelector.SelectedItem as SessionReference;
        var selectedB = CompareSessionBSelector.SelectedItem as SessionReference;
        string? selectedSignal = CompareSessionsSignalSelector.SelectedItem as string;

        if (_comparisonSelection.UpdateSelection(selectedA, selectedB, selectedSignal))
        {
            ClearSessionComparisonPresentation();
        }
    }

    private void ClearSessionComparisonPresentation(string? customBannerMessage = null)
    {
        _lastSessionComparison = null;
        _comparisonSelection.InvalidateResult();
        SessionCompareBannerText.Text = customBannerMessage
            ?? (_comparisonSelection.IsReadyToCompare
                ? $"Selection changed: {_comparisonSelection.ComparisonDisplayLabel}. Click Compare to compute fresh statistics."
                : "Select two workspace-qualified recordings and a signal above to compare statistics and relative-time behavior.");
        SessionCompareStatsGrid.ItemsSource = Array.Empty<SessionStatRow>();
        SignalChartRenderer.Clear(SessionCompareChart);
        SessionCompareChartHeaderText.Text = "Two-Session Relative-Time Overlay — Select two recordings and click Compare.";
        SessionCompareEmptyText.Text = "Comparison cleared — click Compare to evaluate the current selection.";
        SessionCompareEmptyText.Visibility = Visibility.Visible;
    }

    private async void RunSessionCompareButton_Click(object sender, RoutedEventArgs e)
    {
        await RunSessionCompareAsync().ConfigureAwait(true);
    }

    internal async Task RunSessionCompareAsync()
    {
        if (CompareSessionASelector.SelectedItem is not SessionReference selectedA
            || CompareSessionBSelector.SelectedItem is not SessionReference selectedB)
        {
            ShowError("Select Two Sessions", "Choose both Session A and Session B from associated/workspace recordings.");
            return;
        }

        string? signalId = CompareSessionsSignalSelector.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(signalId))
        {
            ShowError("Select Signal", "Choose a Signal ID to compare across the two recordings.");
            return;
        }

        SessionResolutionResult resA = ResolveSessionReference(selectedA);
        if (!resA.IsResolved || resA.ResolvedReference is null)
        {
            string msgA = FormatResolutionError("Session A", resA);
            ClearSessionComparisonPresentation(msgA);
            ShowError("Cannot Resolve Session A", msgA);
            return;
        }

        SessionResolutionResult resB = ResolveSessionReference(selectedB);
        if (!resB.IsResolved || resB.ResolvedReference is null)
        {
            string msgB = FormatResolutionError("Session B", resB);
            ClearSessionComparisonPresentation(msgB);
            ShowError("Cannot Resolve Session B", msgB);
            return;
        }

        SessionReference resolvedA = resA.ResolvedReference;
        SessionReference resolvedB = resB.ResolvedReference;
        _comparisonSelection.UpdateSelection(resolvedA, resolvedB, signalId);
        long cmpGen = Interlocked.Increment(ref _compareGeneration);
        VehicleApplicabilityProfile profileSnapshot = _currentProfile;
        VehicleDefinitionPack? defSnapshot = _activeVehicleDefinition;
        DiagnosticReplayWindow windowSnapshot = _sampleWindow;

        try
        {
            SetBusyState(true, $"Comparing '{signalId}' across {resolvedA.FormatWorkspaceQualifiedLabel()} and {resolvedB.FormatWorkspaceQualifiedLabel()}...");
            Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> opener = SessionOpenerOverride
                ?? ((req, ct) => DesktopSessionService.OpenSessionReadOnlyAsync(
                    req.WorkspaceRoot!,
                    req.SessionId,
                    profileSnapshot,
                    null,
                    defSnapshot,
                    windowSnapshot,
                    recognizeCar: false,
                    ct));

            LoadedDiagnosticSession loadedA = await opener(resolvedA, _windowShutdownCts.Token).ConfigureAwait(true);
            LoadedDiagnosticSession loadedB = await opener(resolvedB, _windowShutdownCts.Token).ConfigureAwait(true);

            if (_disposed || _isClosed || _isShuttingDown || cmpGen != Volatile.Read(ref _compareGeneration))
            {
                return;
            }

            DiagnosticSensorCatalogRow? rowA = DiagnosticSensorCatalogBuilder.Build(loadedA.Report)
                .FirstOrDefault(r => string.Equals(r.SignalId, signalId, StringComparison.Ordinal) && r.ObservationCount > 0);
            DiagnosticSensorCatalogRow? rowB = DiagnosticSensorCatalogBuilder.Build(loadedB.Report)
                .FirstOrDefault(r => string.Equals(r.SignalId, signalId, StringComparison.Ordinal) && r.ObservationCount > 0);

            if (rowA is null || rowB is null)
            {
                string missingLabel = (rowA is null ? resolvedA : resolvedB).FormatWorkspaceQualifiedLabel();
                ClearSessionComparisonPresentation($"Signal '{signalId}' has zero recorded observations in {missingLabel}.");
                return;
            }

            SessionComparisonResult cmp = SessionSignalComparer.Compare(
                loadedA.Report,
                rowA,
                SessionComparisonSelectionState.FormatEndpointLabel(resolvedA),
                loadedB.Report,
                rowB,
                SessionComparisonSelectionState.FormatEndpointLabel(resolvedB));

            if (!_comparisonSelection.TryCommitResult(cmp, resolvedA, resolvedB, signalId))
            {
                return;
            }

            _lastSessionComparison = cmp;
            RenderSessionComparisonResult(cmp, resolvedA, resolvedB);
        }
        catch (OperationCanceledException) when (_disposed || _isClosed || _isShuttingDown)
        {
            // Window closed while comparison load was running.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_disposed && !_isClosed && !_isShuttingDown && cmpGen == Volatile.Read(ref _compareGeneration))
            {
                ShowError("Session Comparison Failed", ex.Message);
            }
        }
        finally
        {
            if (!_disposed && !_isClosed && !_isShuttingDown && cmpGen == Volatile.Read(ref _compareGeneration))
            {
                SetBusyState(false);
            }
        }
    }

    private void RenderSessionComparisonResult(
        SessionComparisonResult cmp,
        SessionReference resolvedA,
        SessionReference resolvedB)
    {
        if (!cmp.IsComparable)
        {
            SessionCompareBannerText.Text = cmp.IncompatibilityReason ?? cmp.AlignmentDisclosure;
            SessionCompareStatsGrid.ItemsSource = Array.Empty<SessionStatRow>();
            SignalChartRenderer.Clear(SessionCompareChart);
            SessionCompareEmptyText.Text = cmp.IncompatibilityReason ?? "Comparison incompatible.";
            SessionCompareEmptyText.Visibility = Visibility.Visible;
            return;
        }

        SessionCompareBannerText.Text =
            $"Comparing {resolvedA.FormatWorkspaceQualifiedLabel()} vs {resolvedB.FormatWorkspaceQualifiedLabel()} ({cmp.SignalId}) • {cmp.AlignmentDisclosure}";
        SignalSummaryStatistics a = cmp.StatsA!;
        SignalSummaryStatistics b = cmp.StatsB!;
        var statRows = new List<SessionStatRow>
        {
            new("Valid Observations", a.ValidCount.ToString(CultureInfo.InvariantCulture), b.ValidCount.ToString(CultureInfo.InvariantCulture), (b.ValidCount - a.ValidCount).ToString("+#;-#;0", CultureInfo.InvariantCulture)),
            new("Missing / Invalid", a.MissingOrInvalidCount.ToString(CultureInfo.InvariantCulture), b.MissingOrInvalidCount.ToString(CultureInfo.InvariantCulture), (b.MissingOrInvalidCount - a.MissingOrInvalidCount).ToString("+#;-#;0", CultureInfo.InvariantCulture)),
            new("Min (" + cmp.Unit + ")", FormatStat(a.Min), FormatStat(b.Min), FormatDelta(cmp.MinDeltaBMinusA)),
            new("Max (" + cmp.Unit + ")", FormatStat(a.Max), FormatStat(b.Max), FormatDelta(cmp.MaxDeltaBMinusA)),
            new("Sample Mean (unweighted)", FormatStat(a.SampleMean), FormatStat(b.SampleMean), FormatDelta(cmp.SampleMeanDeltaBMinusA)),
            new("Median", FormatStat(a.Median), FormatStat(b.Median), FormatDelta(a.Median.HasValue && b.Median.HasValue ? b.Median.Value - a.Median.Value : null)),
            new("Sample StdDev", FormatStat(a.SampleStdDev), FormatStat(b.SampleStdDev), "-"),
            new("Observed Duration (s)", FormatStat(a.ObservedDurationSeconds), FormatStat(b.ObservedDurationSeconds), "-"),
            new("Avg Rate (" + cmp.Unit + "/s)", FormatStat(a.AverageRateOfChangePerSecond), FormatStat(b.AverageRateOfChangePerSecond), "-"),
            new("Sampling Semantics", a.SamplingNote, b.SamplingNote, cmp.StatsA!.IsIrregularlySampled || cmp.StatsB!.IsIrregularlySampled ? "Irregular" : "Nominal"),
        };
        SessionCompareStatsGrid.ItemsSource = statRows;

        if (cmp.ChartProjection is not null)
        {
            SignalChartRenderer.Show(SessionCompareChart, SessionCompareChartHeaderText, SessionCompareEmptyText, cmp.ChartProjection);
        }
    }

    private SessionResolutionResult ResolveSessionReference(SessionReference? reference)
    {
        string[] candidateWorkspaces = string.IsNullOrWhiteSpace(_activeWorkspace) ? [] : [_activeWorkspace];
        ContextStorageOperationResult<IReadOnlyList<VehicleHistoryEntry>> loadResult = DesktopContextStorageCoordinator.Execute(
            "Local Vehicle History",
            _historyStore.FilePath,
            () => _historyStore.LoadForVehicle(_currentProfile.ProfileId));
        IReadOnlyList<VehicleHistoryEntry> historyEntries;
        if (!loadResult.Succeeded)
        {
            _historyLoadWarning = $"{loadResult.ErrorTitle}: {loadResult.UserMessage}";
            FooterStatusText.Text = _historyLoadWarning;
            historyEntries = Array.Empty<VehicleHistoryEntry>();
        }
        else
        {
            _historyLoadWarning = null;
            historyEntries = loadResult.Value ?? Array.Empty<VehicleHistoryEntry>();
        }

        return SessionWorkspaceResolver.Resolve(reference, candidateWorkspaces, historyEntries);
    }

    private static SessionReference? FindMatchingSessionReference(
        IReadOnlyList<SessionReference> candidates,
        SessionReference? target)
    {
        if (target is null)
        {
            return null;
        }

        foreach (SessionReference candidate in candidates)
        {
            if (candidate.HasSameIdentity(target))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string FormatResolutionError(string endpointName, SessionResolutionResult resolution)
    {
        if (resolution.Kind == SessionResolutionKind.Ambiguous && resolution.Candidates.Length > 0)
        {
            string candidateList = string.Join("; ", resolution.Candidates.Select(static c => c.FormatWorkspaceQualifiedLabel()));
            return $"{endpointName}: {resolution.DiagnosticMessage} Candidates: {candidateList}";
        }

        return $"{endpointName}: {resolution.DiagnosticMessage}";
    }

    private string BuildVehicleSummaryText() =>
        _currentProfile == VehicleApplicabilityProfile.Unknown
            ? "Unknown vehicle"
            : string.Join(' ', new[] { _currentProfile.ModelYear?.ToString(CultureInfo.InvariantCulture), _currentProfile.Manufacturer, _currentProfile.Model, _currentProfile.Engine, _currentProfile.Market }.Where(static s => !string.IsNullOrWhiteSpace(s)));

    private static string FormatStat(double? val) =>
        val.HasValue ? val.Value.ToString("0.###", CultureInfo.InvariantCulture) : "-";

    private static string FormatDelta(double? delta) =>
        delta.HasValue ? delta.Value.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture) : "-";

    private void SetBusyState(bool busy, string? message = null)
    {
        Monitor.IsEnabled = !busy;
        Cursor = busy ? Cursors.Wait : null;
        if (!string.IsNullOrWhiteSpace(message))
        {
            FooterStatusText.Text = StatusFor(message, "Opening…");
        }
    }

    private string? TryGetActiveContextWarningSummary()
    {
        var activeWarnings = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(_notesLoadWarning))
        {
            activeWarnings.Add(_notesLoadWarning);
        }

        if (!string.IsNullOrWhiteSpace(_historyLoadWarning))
        {
            activeWarnings.Add(_historyLoadWarning);
        }

        if (!string.IsNullOrWhiteSpace(_guidedLoadWarning))
        {
            activeWarnings.Add(_guidedLoadWarning);
        }

        return activeWarnings.Count == 0 ? null : string.Join(" | ", activeWarnings);
    }

    private void ShowError(string title, string message)
    {
        FooterStatusText.Text = $"{title}: {message}";
        if (ErrorNotifier is not null)
        {
            ErrorNotifier(title, message);
            return;
        }

        if (WarningPresenter is not null)
        {
            WarningPresenter(title, message);
            return;
        }

        MessageBox.Show(this, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private static string? OptionalText(string? raw) =>
        string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();

    private static string ShortDigest(string? digest) =>
        string.IsNullOrWhiteSpace(digest)
            ? "none"
            : digest.Length > 16 ? $"{digest[..16]}..." : digest;

    private static void AppendBullets(StringBuilder sb, string heading, IEnumerable<string> items)
    {
        string[] array = items.ToArray();
        if (array.Length == 0)
        {
            return;
        }

        sb.AppendLine(heading);
        foreach (string item in array)
        {
            sb.AppendLine(CultureInfo.InvariantCulture, $"  - {item}");
        }

        sb.AppendLine();
    }
}
