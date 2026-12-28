#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:property PublishTrimmed=false
#:project ../src/OpenVehicleLab.Desktop/OpenVehicleLab.Desktop.csproj

using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop;

internal static class DesktopReplaySmoke
{
    [STAThread]
    private static void Main()
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var app = new Application();
        app.Resources.Source = new Uri("/OpenVehicleLab.Desktop;component/Workbench.xaml", UriKind.Relative);
        using var window = new MainWindow { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        var monitor = (ReplayMonitor)window.FindName("Monitor");
        var tabs = (TabControl)window.FindName("MainTabs");
        var seek = (Slider)monitor.FindName("Seek");
        var search = (TextBox)monitor.FindName("Search");
        void Click(FrameworkElement parent, string name)
        {
            var button = (ButtonBase)parent.FindName(name);
            Check(button.IsEnabled, name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            window.UpdateLayout();
        }

        window.Show();
        tabs.SelectedItem = window.FindName("MonitorTab");
        window.UpdateLayout();
        Check(((FrameworkElement)monitor.FindName("Welcome")).IsVisible, "empty state");
        Click(monitor, "Start");
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (!monitor.IsEnabled && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }

        window.UpdateLayout();
        Check(seek.Maximum > 0, "multi-sample demo");
        string folder = Directory.CreateTempSubdirectory("ovl-monitor-").FullName;
        Console.WriteLine($"Synthetic previews: {folder}");
        foreach (var (width, height) in new[] { (1360, 860), (1020, 680) })
        {
            window.Width = width;
            window.Height = height;
            window.UpdateLayout();
            var plot = (FrameworkElement)monitor.FindName("Chart");
            Check(plot.IsVisible && plot.ActualHeight >= 80 && AutomationProperties.GetName(plot).StartsWith("Telemetry chart of", StringComparison.Ordinal), "chart");
            var frame = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var root = (Grid)window.Content;
            root.Background = window.Background;
            frame.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = File.Create(Path.Combine(folder, $"ovl-monitor-{width}.png"));
            encoder.Save(output);
        }

        var segments = (ComboBox)monitor.FindName("Segments");
        Check(segments.Items.Count > 1, "segments");
        segments.SelectedIndex = 1;
        Check(seek.Value == 0, "segment start");
        segments.SelectedIndex = 0;
        Click(monitor, "Next");
        Check(seek.Value == 1, "step");
        Click(monitor, "Previous");
        Check(seek.Value == 0, "reverse");
        Click(monitor, "Play");
        Check(AutomationProperties.GetName((Button)monitor.FindName("Play")) == "Pause", "play");
        deadline = DateTime.UtcNow.AddSeconds(5);
        while (seek.Value == 0 && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(10);
        }

        Check(seek.Value > 0, "timer");
        Click(monitor, "Play");
        seek.Value = 3;
        Check(((TextBlock)monitor.FindName("Reading")).Text.Contains("invalid", StringComparison.OrdinalIgnoreCase), "invalid sample");
        seek.Value = seek.Maximum;
        Check(!((Button)monitor.FindName("Next")).IsEnabled, "end boundary");
        search.Text = "no-such-signal";
        Check(!seek.IsVisible, "empty filter");
        Click(monitor, "ClearSearch");
        Click(monitor, "Next");
        string source = ((TextBlock)monitor.FindName("Source")).Text;
        Click(monitor, "InspectButton");
        var sample = (DiagnosticSensorHistoryItem)((DataGrid)window.FindName("SensorHistoryGrid")).SelectedItem;
        Check(tabs.SelectedItem == window.FindName("SensorTab") && source.Contains($"#{sample.AppendIndex} ", StringComparison.Ordinal), "history identity");
        Click(window, "ReplaySampleButton");
        Check(tabs.SelectedItem == window.FindName("MonitorTab") && seek.Value == 1, "return to replay");
        Click(monitor, "InspectButton");
        Click(window, "JumpToHistoryEvidenceButton");
        Check(tabs.SelectedItem == window.FindName("EvidenceTab") && ((DataGrid)window.FindName("RawEvidenceGrid")).SelectedItem != null, "evidence");

        // Verify Physical live stays locked, then exercise Monitor Simulator acquisition end-to-end
        Check(!((ButtonBase)window.FindName("MonitorModePhysicalButton")).IsEnabled, "physical mode locked");
        tabs.SelectedItem = window.FindName("MonitorTab");
        Click(window, "MonitorModeSimulatorButton");
        var simulator = (AcquisitionMonitor)window.FindName("SimulatorMonitor");
        Check(simulator.Visibility == Visibility.Visible && monitor.Visibility == Visibility.Collapsed, "simulator mode visible");

        Click(simulator, "ConnectSimulatorButton");
        var simStart = (Button)simulator.FindName("StartRecordingButton");
        deadline = DateTime.UtcNow.AddSeconds(15);
        while (!simStart.IsEnabled && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(15);
        }

        Check(simStart.IsEnabled, "simulator ready");

        var recTask = simulator.StartRecordingAsync(maxCycles: 2, pollInterval: TimeSpan.FromMilliseconds(20));
        var openSimSessionBtn = (Button)simulator.FindName("OpenSessionButton");
        deadline = DateTime.UtcNow.AddSeconds(15);
        while ((!recTask.IsCompleted || !openSimSessionBtn.IsEnabled) && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(15);
        }

        recTask.GetAwaiter().GetResult();
        Check(openSimSessionBtn.IsEnabled, "simulator recorded session confirmed");
        Check(((TextBlock)simulator.FindName("AcqDtcSummaryText")).Text.Contains("P0171", StringComparison.Ordinal), "simulator DTC captured");
        Check(((TextBlock)simulator.FindName("AcqReading")).Text.StartsWith("STALE:", StringComparison.Ordinal), "post-stop stale reading indicator");

        foreach (var (width, height) in new[] { (1360, 860), (1020, 680) })
        {
            window.Width = width;
            window.Height = height;
            window.UpdateLayout();
            var acqPlot = (FrameworkElement)simulator.FindName("AcqChart");
            Check(acqPlot.ActualHeight >= 80, "simulator chart surface height");
            var frame = new RenderTargetBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
            var root = (Grid)window.Content;
            root.Background = window.Background;
            frame.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var output = File.Create(Path.Combine(folder, $"ovl-simulator-{width}.png"));
            encoder.Save(output);
        }

        // Open captured simulator session in Replay / Faults and confirm handoff
        Click(simulator, "OpenSessionButton");
        deadline = DateTime.UtcNow.AddSeconds(15);
        while (monitor.Visibility != Visibility.Visible && DateTime.UtcNow < deadline)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Thread.Sleep(15);
        }

        Check(monitor.Visibility == Visibility.Visible && seek.Maximum > 0, "captured session replayed in ReplayMonitor");

        window.Close();
        Console.WriteLine("Desktop replay + simulator smoke passed.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
