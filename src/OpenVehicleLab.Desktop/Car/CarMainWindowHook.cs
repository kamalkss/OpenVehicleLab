using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Desktop.Car;
using OpenVehicleLab.Desktop.Car.Wizard;
using OpenVehicleLab.Desktop.Controls.Chrome;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop;

public partial class MainWindow
{
    private CarHomeView? _carView;

    internal CarHomeView? CarView => _carView;

    partial void InitializeCar()
    {
        if (!OperatingSystem.IsWindows() ||
            CanMonitor.Parent is not Grid monitorArea)
        {
            return;
        }

        _carView = new CarHomeView(
            () => new ConnectWizardView(
                CarLiveView.Routes(),
                PermissionPanel.For(OpenPolicyLocation.DefaultPath()),
                NewWizardHost()),
            () => new CarLiveView(
                MonitorCreated, ShowLinkState, async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, EvidenceTab))
            {
                Workspace = () => string.IsNullOrWhiteSpace(CarWorkspace) ? AcquisitionMonitor.DefaultCarWorkspace : CarWorkspace,
            })
        {
            Visibility = Visibility.Collapsed,
        };
        Grid.SetRow(_carView, Grid.GetRow(CanMonitor));
        monitorArea.Children.Add(_carView);
        CarViewShutdown = _carView.ShutdownAsync;
        Closed += (_, _) => _carView.Dispose();

        ReadCar = ShowCarView;
        AddMonitorMode("MonitorModeCarButton", "Live car", SessionContextMode.LiveCar, (_, _) => ShowCarView());
    }

    internal WizardHost NewWizardHost() => new()
    {
        MonitorCreated = MonitorCreated,
        LinkChanged = ShowLinkState,
        OpenRecording = OpenForWizardAsync,
        ShowSensors = () => MainTabs.SelectedItem = SensorTab,
        ShowCheckUp = OpenCheckUpAfterReading,
        ExportReport = ExportReportAsync,
        CopyText = Clipboard.SetText,
        KeepAdapterReport = (session, text) => _adapterReports[session] = text,
        KeepGuidedResult = (session, result) => _guidedTests[session] = result,
        ReadPc = () => PcReader.ReadAsync(string.IsNullOrWhiteSpace(CarWorkspace) ? AcquisitionMonitor.DefaultCarWorkspace : CarWorkspace),
        LastCar = LastCar.ForThisUser(),
        TestResults = new LocalGuidedTestStore(),
        NewCards = NewLiveCards,
    };

    private void MonitorCreated(AcquisitionMonitor monitor)
    {
        CarMonitor = monitor;
        monitor.SetWorkspaceRoot(CarWorkspace);
        monitor.OpenCapturedSession = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, MonitorTab);
        monitor.InspectCapturedEvidence = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, EvidenceTab);
        monitor.OpenCapturedFaults = async (ws, sid) => await OpenSimulatedSessionAsync(ws, sid, FaultTab);
    }

    /// <summary>Opens a recording for every tab, and stays on the page that asked.</summary>
    private async Task<SessionOverview?> OpenForWizardAsync(string workspace, string sessionId)
    {
        OpeningByItself = true;
        try
        {
            if (!await OpenSessionCoreAsync(new SessionReference(workspace, sessionId)).ConfigureAwait(true))
            {
                return null;
            }
        }
        finally
        {
            OpeningByItself = false;
        }

        if (_loadedSession is not { } session)
        {
            return null;
        }

        CancellationToken stop = _windowShutdownCts.Token;
        VehicleDefinitionPack? definition = _activeVehicleDefinition;
        try
        {
            return (await Task.Run(() => ReadForReportAsync(session, definition, limits: null, stop), stop).ConfigureAwait(true)).Overview();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The recording's overview could not be made: {ex.Message}");
            return null;
        }
    }

    /// <summary>In the window header, so it shows on every tab.</summary>
    private void ShowLinkState(CarLinkState state)
    {
        string text = state switch
        {
            CarLinkState.ReadingCar => "CAR CONNECTED",
            CarLinkState.ReadingPretendCar => "PRETEND CAR CONNECTED",
            CarLinkState.ListeningToCar => "LISTENING TO CAR",
            _ => "OFFLINE",
        };
        string detail = state switch
        {
            CarLinkState.None => "No hardware",
            CarLinkState.ListeningToCar => "Nothing is sent",
            _ => "Read requests only",
        };
        SetLinkChip(text, detail, state != CarLinkState.None);
    }

    partial void HideCarView()
    {
        if (_carView is not null)
        {
            _carView.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowCarView()
    {
        if (_carView is null)
        {
            return;
        }

        if (SimulatorMonitor.IsRecording)
        {
            MessageBox.Show(
                this,
                "Stop the active simulator recording before switching to the car.",
                "Active Acquisition Recording",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            SelectMonitorMode(_activeMode);
            return;
        }

        Monitor.Pause();
        HideBenchView();
        foreach (UIElement view in new UIElement[] { Monitor, SimulatorMonitor, CanMonitor })
        {
            view.Visibility = Visibility.Collapsed;
        }

        CarMonitor?.SetWorkspaceRoot(CarWorkspace);
        _carView.Visibility = Visibility.Visible;
        MonitorModeStatusText.Text = "Mode: Live car (listen only, or approved read requests)";
        SelectMonitorMode("MonitorModeCarButton"); // First, so that the Simple view knows this page is needed.
        MainTabs.SelectedItem = MonitorTab;
    }

    partial void ShowSimpleCarView() => _carView?.ShowOnlySteps(IsSimple);
}
