using System.ComponentModel;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop.Bench;

/// <summary>Live listen-only view of the isolated desk bench. Never for a vehicle.</summary>
[SupportedOSPlatform("windows")]
internal sealed class BenchLiveView : UserControl, IDisposable
{
    private static readonly TimeSpan CaptureLimit = TimeSpan.FromMinutes(5);

    private readonly PassiveCanMonitorController _controller = new();
    private readonly BenchPortInventory _inventory = new();
    private readonly DispatcherTimer _limit = new() { Interval = CaptureLimit };
    private readonly ComboBox _ports = new() { Width = 340, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _refresh = new() { Content = "Detect boards" };
    private readonly Button _start = new() { Content = "Start live" };
    private readonly Button _stop = new() { Content = "Stop", IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly TextBlock _rpm = Gauge();
    private readonly TextBlock _speed = Gauge();
    private readonly TextBlock _gear = Gauge();
    private readonly TextBlock _throttle = Gauge();
    private readonly TextBlock _coolant = Gauge();
    private readonly CanIdTableView _frames = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly DispatcherTimer _age = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly BenchReadings _readings = new();

    /// <summary>True from just before the board's port is opened until the capture has ended.</summary>
    public event Action<bool>? LinkChanged;

    public BenchLiveView()
    {
        var bar = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _ports, _refresh, _start, _stop })
        {
            bar.Children.Add(element);
        }

        var gauges = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach ((string label, TextBlock value) in new[]
                 {
                     ("ENGINE", _rpm), ("SPEED", _speed), ("GEAR", _gear), ("THROTTLE", _throttle), ("COOLANT", _coolant),
                 })
        {
            var stack = new StackPanel();
            var caption = new TextBlock { Text = label, HorizontalAlignment = HorizontalAlignment.Center };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            stack.Children.Add(caption);
            stack.Children.Add(value);
            var gauge = new Border { Margin = new Thickness(3), Padding = new Thickness(6), Child = stack };
            gauge.SetResourceReference(StyleProperty, "Card");
            gauges.Children.Add(gauge);
        }

        AutomationProperties.SetName(_ports, "Listener board port");

        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            Text = "LIVE   /   DESK BENCH (listen-only, never a vehicle)",
            FontWeight = FontWeights.Bold,
            Margin = new Thickness(0, 0, 0, 8),
        });
        top.Children.Add(bar);
        top.Children.Add(_status);
        top.Children.Add(gauges);

        var root = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_frames);
        Content = root;

        _refresh.Click += (_, _) => Detect();
        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += (_, _) => _controller.RequestStop();
        _limit.Tick += (_, _) => _controller.RequestStop();
        _age.Tick += (_, _) => _frames.Show(_controller.ReadLiveIds());
        _controller.SnapshotChanged += snapshot => Dispatcher.BeginInvoke(() => Show(snapshot));
        Detect();
    }

    private static TextBlock Gauge() => new()
    {
        Text = "--",
        FontSize = 28,
        FontWeight = FontWeights.SemiBold,
        HorizontalAlignment = HorizontalAlignment.Center,
    };

    private void Detect()
    {
        try
        {
            _ports.ItemsSource = ClosedPolicyEndpointSelector
                .MapDescriptors(_inventory.ReadPresentPorts(), generation: 1)
                .Where(d => d.Role == DeviceRole.UsbCaptureBridge)
                .OrderBy(d => d.CurrentPort, StringComparer.Ordinal)
                .Select(d => d.CurrentPort)
                .ToArray();
            _ports.SelectedIndex = _ports.Items.Count > 0 ? 0 : -1;
            _status.Text = _ports.Items.Count == 0
                ? "No USB capture board detected. Plug the listener board in and press Detect boards."
                : $"Detected {_ports.Items.Count} board port(s). Pick the listener, press RESET on that board, then Start live.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _status.Text = $"The device list could not be read: {ex.Message}";
        }
    }

    private async Task StartAsync()
    {
        if (_ports.SelectedItem is not string port)
        {
            _status.Text = "Select the listener port first.";
            return;
        }

        ClosedPolicySelectionResult selection = ClosedPolicyEndpointSelector.Select(_inventory, port, generation: 1);
        if (!selection.IsFound || selection.Descriptor is null)
        {
            _status.Text = selection.FailureMessage;
            return;
        }

        ClosedPolicyHostConfig host = ClosedPolicyHostConfig.CreateBenchComposition(
            allowBenchComposition: true,
            OpenPolicyLocation.DefaultPath(),
            _inventory,
            new BenchSerialTransportFactory(),
            buildId: BenchBuild.Id,
            ownerId: "desktop-bench");
        string workspace = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "OpenVehicleLab-bench-workspace");
        string session = $"live-{DateTime.UtcNow:yyyyMMdd-HHmmss}";

        _start.IsEnabled = false;
        _stop.IsEnabled = true;
        _status.Text = $"Opening {port}...";
        _limit.Start();
        _age.Start();
        LinkChanged?.Invoke(true);
        try
        {
            ClosedPolicyStartResult result = await Task.Run(() => _controller.StartClosedPolicyCaptureAsync(
                host, OpenScope.G1CanListenOnly, selection.Descriptor, workspace, session, CaptureLimit));
            PassiveCanMonitorSnapshot last = _controller.GetSnapshot();
            _status.Text = result.Started
                ? $"Stopped ({last.State}). Saved session '{session}', {last.ConfirmedObservationCount} records. {last.FailureDetail} {last.RecorderNote}".TrimEnd()
                : $"Not started: {result.Decision.Message} Build id: {BenchBuild.Id}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _status.Text = $"Capture failed: {ex.Message}";
        }
        finally
        {
            _limit.Stop();
            _age.Stop();
            LinkChanged?.Invoke(false);
            _start.IsEnabled = true;
            _stop.IsEnabled = false;
        }
    }

    private void Show(PassiveCanMonitorSnapshot snapshot)
    {
        if (snapshot.ProvisionalRows.IsDefaultOrEmpty)
        {
            return;
        }

        CanFrameDisplayRow[] latest = [.. snapshot.ProvisionalRows
            .GroupBy(r => r.Id)
            .Select(g => g.Last())
            .OrderBy(r => r.Id, StringComparer.Ordinal)];
        foreach (CanFrameDisplayRow row in latest)
        {
            _readings.Apply(row.Id, row.Bytes);
        }

        _rpm.Text = BenchReadings.Format(_readings.Rpm, "rpm");
        _speed.Text = BenchReadings.Format(_readings.SpeedKmh, "km/h");
        _gear.Text = _readings.Gear is { } gear ? (gear == 0 ? "N" : gear.ToString(System.Globalization.CultureInfo.InvariantCulture)) : "--";
        _throttle.Text = BenchReadings.Format(_readings.ThrottlePercent, "%");
        _coolant.Text = BenchReadings.Format(_readings.CoolantC, "°C");
        _frames.Show(_controller.ReadLiveIds());
        _status.Text = $"LIVE ({snapshot.State}): {snapshot.ProvisionalFrameCount} frames received. Stops by itself after {CaptureLimit.TotalMinutes:0} minutes.";
    }

    public void Dispose()
    {
        _limit.Stop();
        _age.Stop();
        _ = _controller.DisposeAsync().AsTask();
        GC.SuppressFinalize(this);
    }
}
