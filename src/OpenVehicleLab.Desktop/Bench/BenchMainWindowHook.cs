using System.IO;
using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Desktop.Bench;
using OpenVehicleLab.Desktop.Controls.Chrome;

namespace OpenVehicleLab.Desktop.Bench
{
    /// <summary>Identity of this bench build; a grant is valid only for the exact build named in it.</summary>
    internal static class BenchBuild
    {
        public static string Id { get; } = BuildIdentity.Compute(BuildIdentity.CollectInputs(typeof(MainWindow).Assembly));
    }
}

namespace OpenVehicleLab.Desktop
{
    public partial class MainWindow
    {
        private BenchLiveView? _benchView;

        partial void InitializeBench()
        {
            if (!OperatingSystem.IsWindows() ||
                CanMonitor.Parent is not Grid monitorArea)
            {
                return;
            }

            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "bench-build-id.txt"), BenchBuild.Id);
            _benchView = new BenchLiveView { Visibility = Visibility.Collapsed };
            _benchView.LinkChanged += linked => SetLinkChip(
                linked ? "LISTENING TO DESK BENCH" : "OFFLINE",
                linked ? "Nothing is sent" : "No hardware",
                linked);
            Grid.SetRow(_benchView, Grid.GetRow(CanMonitor));
            monitorArea.Children.Add(_benchView);
            Closed += (_, _) =>
            {
                if (OperatingSystem.IsWindows())
                {
                    _benchView.Dispose();
                }
            };

            AddMonitorMode("MonitorModeBenchButton", "Live desk bench", SessionContextMode.DeskBench, (_, _) => ShowBenchView());
            if (Environment.GetCommandLineArgs().Contains("--bench-live"))
            {
                Loaded += (_, _) => ShowBenchView();
            }
        }

        partial void HideBenchView()
        {
            if (_benchView is not null && OperatingSystem.IsWindows())
            {
                _benchView.Visibility = Visibility.Collapsed;
            }
        }

        private void ShowBenchView()
        {
            if (_benchView is null || !OperatingSystem.IsWindows())
            {
                return;
            }

            if (SimulatorMonitor.IsRecording)
            {
                MessageBox.Show(
                    this,
                    "Stop the active simulator recording before switching to the live bench.",
                    "Active Acquisition Recording",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                SelectMonitorMode(_activeMode);
                return;
            }

            Monitor.Pause();
            Monitor.Visibility = Visibility.Collapsed;
            SimulatorMonitor.Visibility = Visibility.Collapsed;
            CanMonitor.Visibility = Visibility.Collapsed;
            _benchView.Visibility = Visibility.Visible;
            MonitorModeStatusText.Text = "Mode: Live desk bench (listen-only)";
            MainTabs.SelectedItem = MonitorTab;
            SelectMonitorMode("MonitorModeBenchButton");
        }
    }
}
