using System.Collections.Immutable;
using System.ComponentModel;
using System.IO;
using System.Runtime.Versioning;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Cli.Hosting;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Car.Enhanced;
using OpenVehicleLab.Desktop.Acquisition;
using OpenVehicleLab.Desktop.Bench;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>What the window header should say about the car link.</summary>
internal enum CarLinkState
{
    None,
    ReadingCar,
    ReadingPretendCar,
    ListeningToCar,
}

/// <summary>Choose the car, the board and the purpose, then listen, or read live values and fault codes. Parked car only.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class CarLiveView : UserControl, IDisposable
{
    /// <summary>The grant must cover all of this, and the link refuses to send anything after it.</summary>
    public static readonly TimeSpan ConnectionLimit = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan StopBeforeLimit = TimeSpan.FromSeconds(30);

    private static readonly string BuildId = BuildIdentity.Compute(BuildIdentity.CollectInputs(typeof(MainWindow).Assembly));

    internal static string CurrentBuildId => BuildId;

    /// <summary>Where "J2534 Pass-Thru adapter" is in the list of what to read.</summary>
    internal const int J2534Target = 6;

    /// <summary>Where "Multi-module scan (G4)" is in that list.</summary>
    internal const int ModuleScanTarget = 7;

    private static readonly ImmutableArray<OpenScope> PretendCarPurpose = [OpenScope.BenchPretendCar];
    private static readonly ImmutableArray<OpenScope> ReadPurpose = [OpenScope.G3CarRead];
    private static readonly ImmutableArray<OpenScope> ListenPurpose = [OpenScope.G2CarListen];

    private readonly IPnpPortInventoryProvider _inventory;
    private readonly string _policyPath;
    private readonly PermissionPanel _permission;
    private readonly Action<AcquisitionMonitor> _monitorCreated;
    private readonly Action<CarLinkState> _linkChanged;
    private readonly Action<string, string> _openRecording;
    private readonly DispatcherTimer _limit = new() { Interval = ConnectionLimit - StopBeforeLimit };
    private readonly ComboBox _cars = new() { Width = 300, Margin = new Thickness(0, 0, 8, 0), ItemsSource = CarProfile.Selectable };
    private readonly MakeGroupPicker _makeGroup = new() { Width = 260, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Try250KbitOption _try250 = new();
    private readonly ComboBox _targets = new()
    {
        Width = 220,
        Margin = new Thickness(0, 0, 8, 0),
        ItemsSource = new[] { "Pretend car on the desk", "Real car, parked", "Real car, listen only", "Bluetooth adapter", "USB OBD-II adapter", "Bluetooth LE (BLE) adapter", "J2534 Pass-Thru adapter", "Multi-module scan (G4)" },
    };
    private readonly ComboBox _ports = new() { Width = 110, Margin = new Thickness(0, 0, 8, 0) };
    private readonly Button _refresh = new() { Content = "Detect board" };
    private readonly TextBlock _boardStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 6) };
    private readonly TextBlock _bannerText = new() { Foreground = Brushes.White, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
    private readonly Border _banner;
    private readonly ContentControl _host = new() { Focusable = false };
    private AcquisitionMonitor? _monitor;
    private CarListenView? _listener;

    private readonly BleRoute _bleRoute;
    private readonly BluetoothRoute _bluetoothRoute;
    private readonly UsbObdRoute _usbRoute;
    private readonly J2534Route _j2534Route;

    /// <param name="inventory">For tests: the ports to show instead of this PC's.</param>
    /// <param name="policyPath">For tests: a permission file other than the owner's.</param>
    /// <param name="j2534">For tests: pretend drivers instead of the ones installed on this PC.</param>
    public CarLiveView(
        Action<AcquisitionMonitor> monitorCreated,
        Action<CarLinkState> linkChanged,
        Action<string, string> openRecording,
        IPnpPortInventoryProvider? inventory = null,
        string? policyPath = null,
        J2534Route? j2534 = null)
    {
        _inventory = inventory ?? new BenchPortInventory();
        _policyPath = policyPath ?? OpenPolicyLocation.DefaultPath();
        _bleRoute = new BleRoute(() => BleConfig(_policyPath));
        _bluetoothRoute = new BluetoothRoute(_inventory, ReaderConfig);
        _usbRoute = new UsbObdRoute(_inventory, ReaderConfig, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase));
        _j2534Route = j2534 ?? CreateJ2534Route(_policyPath);
        _permission = PermissionPanel.For(_policyPath);
        _permission.SearchAgain = SearchAgain;
        _permission.Margin = new Thickness(0, 0, 0, 8);
        _linkChanged = linkChanged;
        _openRecording = openRecording;
        _monitorCreated = monitorCreated;
        _banner = new Border { Child = _bannerText, Background = Brushes.Firebrick, Padding = new Thickness(10, 6, 10, 6), Visibility = Visibility.Collapsed };

        var bar = new WrapPanel();
        foreach (UIElement element in new UIElement[] { _targets, _cars, _makeGroup, _try250, _ports, _refresh })
        {
            bar.Children.Add(element);
        }

        AutomationProperties.SetName(_targets, "What to read");
        AutomationProperties.SetName(_cars, "Car profile");
        AutomationProperties.SetName(_ports, "Board port");

        var top = new StackPanel { Margin = new Thickness(14, 10, 14, 0) };
        top.Children.Add(_banner);
        top.Children.Add(bar);
        top.Children.Add(_boardStatus);
        top.Children.Add(_status);
        top.Children.Add(_permission);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_host);
        Content = root;

        _targets.SelectedIndex = 0;
        _cars.SelectedIndex = 0;
        _targets.SelectionChanged += (_, _) => Rebuild();
        _cars.SelectionChanged += (_, _) =>
        {
            _permission.Car = CarName;
            _makeGroup.ShowFor(Car);
            _try250.ShowFor(Car);

            // The adapter lists do not depend on the car, and a check may be running.
            if (_host.Content is MultiModuleScanView scan)
            {
                _makeGroup.Visibility = Visibility.Collapsed;
                _try250.Visibility = Visibility.Collapsed;
                if (Car is { } chosen)
                {
                    scan.Car = chosen;
                }
            }
            else if (_host.Content is not IAdapterView)
            {
                Rebuild();
            }
        };
        _ports.SelectionChanged += (_, _) => ShowBoardPermission();
        _refresh.Click += (_, _) => Detect();
        _limit.Tick += async (_, _) =>
        {
            _limit.Stop();
            if (_monitor is { } monitor)
            {
                await monitor.DisconnectSimulatorAsync();
                _status.Text = $"Disconnected: one connection may last at most {ConnectionLimit.TotalMinutes:0} minutes. Connect again to continue.";
            }
        };
        _permission.Car = CarName;
        _makeGroup.ShowFor(Car);
        _try250.ShowFor(Car);
        Detect();
        Rebuild();
    }

    private string CarName => (_cars.SelectedItem as CarProfile)?.Name ?? string.Empty;

    /// <summary>The chosen car, with the make group a person chose for a car of any make.</summary>
    private CarProfile? Car => _cars.SelectedItem is CarProfile car ? _try250.Apply(_makeGroup.Apply(car)) : null;

    private bool Bluetooth => _targets.SelectedIndex == 3;

    private bool Usb => _targets.SelectedIndex == 4;

    private bool Ble => _targets.SelectedIndex == 5;

    private bool J2534 => _targets.SelectedIndex == J2534Target;

    private bool ModuleScan => _targets.SelectedIndex == ModuleScanTarget;

    private bool CommercialAdapter => Bluetooth || Usb || Ble || J2534 || ModuleScan;

    /// <summary>Where a module scan saves its recording.</summary>
    internal Func<string> Workspace { get; set; } = static () => AcquisitionMonitor.DefaultCarWorkspace;

    private bool ListenOnly => _targets.SelectedIndex == 2;

    private CarReaderTarget Target => _targets.SelectedIndex == 1 || CommercialAdapter ? CarReaderTarget.Car : CarReaderTarget.BenchPretendCar;

    /// <summary>One monitor per choice, so a recording can never change car or purpose halfway.</summary>
    private void Rebuild()
    {
        ClearHost();
        _permission.Visibility = Visibility.Visible;
        _makeGroup.ShowFor(Car);
        _try250.ShowFor(Car);
        _permission.ClearRefusal();
        ShowBoardPermission();
        _ports.Visibility = _refresh.Visibility = _boardStatus.Visibility =
            CommercialAdapter ? Visibility.Collapsed : Visibility.Visible;
        if (Bluetooth)
        {
            var adapters = new BluetoothAdapterView(_bluetoothRoute);
            adapters.ReadRequested += ReadThroughAdapter;
            ShowAdapters(adapters);
            _status.Text = "Find your Bluetooth OBD adapter. Checking it asks the car nothing. \"Read this car\" sends read requests: " +
                "parked car only, handbrake on, ignition on. Unplug the adapter after use.";
            return;
        }

        if (Usb)
        {
            var adapters = new UsbObdAdapterView(_usbRoute);
            adapters.ReadRequested += ReadThroughUsbAdapter;
            ShowAdapters(adapters);
            _status.Text = "Plug the USB OBD adapter into the car and this PC. Checking it asks the car nothing. \"Read this car\" sends read requests: " +
                "parked car only, handbrake on, ignition on. Unplug the adapter after use.";
            return;
        }

        if (Ble)
        {
            var adapters = new BleAdapterView(_bleRoute);
            adapters.ReadRequested += ReadThroughBleAdapter;
            ShowAdapters(adapters);
            _status.Text = "For adapters without a COM port. Plug the adapter into the car and press Search: it need not be paired in Windows. Checking it asks the car nothing. " +
                "\"Read this car\" sends read requests: parked car only, handbrake on, ignition on. Unplug the adapter after use.";
            return;
        }

        if (J2534)
        {
            var adapters = new J2534AdapterView(_j2534Route);
            adapters.ReadRequested += ReadThroughJ2534;
            ShowAdapters(adapters);
            _status.Text = "For a J2534 Pass-Thru interface with a 64-bit driver installed. Plug it into this PC and the car. Checking it asks the car nothing. " +
                "\"Read this car\" sends read requests: parked car only, handbrake on, ignition on. Unplug the interface after use.";
            return;
        }

        if (ModuleScan)
        {
            var scan = new MultiModuleScanView(
                token => MultiModuleAdapters.SearchAsync(_bleRoute, _usbRoute, _j2534Route, token),
                () => Workspace(),
                _openRecording,
                Clipboard.SetText);
            if (Car is { } chosen)
            {
                scan.Car = chosen;
            }

            scan.BusyChanged += () => _cars.IsEnabled = _targets.IsEnabled = !scan.IsBusy;
            _makeGroup.Visibility = Visibility.Collapsed;
            _try250.Visibility = Visibility.Collapsed;
            _permission.Visibility = Visibility.Collapsed;
            _host.Content = scan;
            _status.Text = "Reads the fault codes of several modules, not only the engine. It needs its own G4 permission, which no button gives.";
            return;
        }

        if (_cars.SelectedItem is not CarProfile car)
        {
            return;
        }

        if (car.IsBlocked)
        {
            _status.Text = car.IsGeneric
                ? "Our own reader has no profile for a car of any make. Choose a Bluetooth LE, USB or J2534 adapter above."
                : $"{car.Name} cannot be connected yet: first confirm which network its diagnostic socket uses.";
            return;
        }

        if (ListenOnly)
        {
            ShowListener(car);
            return;
        }

        CarReaderTarget target = Target;
        var monitor = new AcquisitionMonitor(ElmConnectionProfile.CreateCarReader(car, target), () => Opening(() => OpenLink(target)));
        monitor.StatusChanged += _ => ShowConnection();
        _monitor = monitor;
        _host.Content = monitor;
        _monitorCreated(monitor);
        _status.Text = target == CarReaderTarget.Car
            ? "Parked car only: handbrake on, ignition on. Set the reader's ARM switch on only when you are ready. Stop if any warning lamp appears."
            : "Connect the reader board to the second board on the desk. Values are invented.";
        ShowConnection();
    }

    public void Dispose()
    {
        ClearHost();
        GC.SuppressFinalize(this);
    }

    /// <summary>Stops an active listen and lets it finish its recording. Completes at once when nothing is listening.</summary>
    internal Task ShutdownAsync() => (_host.Content as MultiModuleScanView)?.ShutdownAsync() ?? _listener?.ShutdownAsync() ?? Task.CompletedTask;

    /// <summary>Something is connected, connecting, searching, checking or listening.</summary>
    internal bool IsBusy => _monitor is { IsConnected: true } or { IsLifecycleActive: true }
        || _host.Content is IAdapterView { IsBusy: true }
        || _host.Content is MultiModuleScanView { IsBusy: true }
        || !_targets.IsEnabled;

    internal int TargetIndex { set => _targets.SelectedIndex = value; }

    internal int CarIndex { set => _cars.SelectedIndex = value; }

    internal CarBrandFamily MakeGroup { set => _makeGroup.SelectedIndex = (int)value; }

    internal PermissionPanel Permission => _permission;

    internal object? HostedContent => _host.Content;

    internal DispatcherTimer Limit => _limit;

    /// <summary>Lets go of whatever is in the view. Tab switches do not come here; choosing something else and closing do.</summary>
    private void ClearHost()
    {
        if (_host.Content is IAdapterView adapterView)
        {
            adapterView.StateChanged -= ShowAdapterPermission;
            adapterView.Refused -= _permission.ShowRefusal;
        }

        _permission.IsEnabled = true;
        if (_host.Content is BluetoothAdapterView adapters)
        {
            adapters.ReadRequested -= ReadThroughAdapter;
        }
        else if (_host.Content is UsbObdAdapterView usbAdapters)
        {
            usbAdapters.ReadRequested -= ReadThroughUsbAdapter;
        }
        else if (_host.Content is BleAdapterView bleAdapters)
        {
            bleAdapters.ReadRequested -= ReadThroughBleAdapter;
            bleAdapters.Dispose();
        }
        else if (_host.Content is J2534AdapterView j2534Adapters)
        {
            j2534Adapters.ReadRequested -= ReadThroughJ2534;
            j2534Adapters.Dispose();
        }

        if (_listener is not null)
        {
            _listener.Refused -= _permission.ShowRefusal;
        }

        (_host.Content as MultiModuleScanView)?.Dispose();
        _limit.Stop();
        KeepPcAwake(false);
        _monitor?.Dispose();
        _monitor = null;
        _listener?.Dispose();
        _listener = null;
        _host.Content = null;
        _banner.Visibility = Visibility.Collapsed;
    }

    private void ShowAdapters(IAdapterView adapters)
    {
        adapters.StateChanged += ShowAdapterPermission;
        adapters.Refused += _permission.ShowRefusal;
        _host.Content = adapters;
        ShowAdapterPermission();
    }

    private void ShowAdapterPermission()
    {
        if (_host.Content is IAdapterView adapters)
        {
            _permission.IsEnabled = !adapters.IsBusy;
            _permission.Show(adapters.Permission);
            if (adapters.IsBusy)
            {
                _permission.ClearRefusal();
            }
        }
    }

    /// <summary>The ESP32 board on the chosen port, for the chosen purpose only.</summary>
    private void ShowBoardPermission()
    {
        if (CommercialAdapter)
        {
            return;
        }

        ClosedPolicyEndpointDescriptor? board = _ports.SelectedItem is string port && _cars.SelectedItem is CarProfile { IsBlocked: false }
            ? ClosedPolicyEndpointSelector.Select(_inventory, port, generation: 1) is { IsFound: true } found ? found.Descriptor : null
            : null;
        _permission.Show(board?.DeviceInstanceId is { } identity
            ? new PermissionRequest(
                $"Board on {board.CurrentPort}",
                DeviceRole.UsbCaptureBridge,
                identity,
                BuildId,
                ListenOnly ? ListenPurpose : Target == CarReaderTarget.Car ? ReadPurpose : PretendCarPurpose)
            : null);
    }

    private void SearchAgain()
    {
        if (!CommercialAdapter)
        {
            Detect();
            return;
        }

        if (_host.Content is not IAdapterView)
        {
            Rebuild();
        }

        (_host.Content as IAdapterView)?.SearchAgain();
    }

    /// <summary>Runs one open for a monitor, which shows the message itself, and lets the permission panel offer the way out.</summary>
    private T Opening<T>(Func<T> open)
    {
        Dispatcher.BeginInvoke(_permission.ClearRefusal);
        try
        {
            return open();
        }
        catch (OpenRefusedException ex)
        {
            Dispatcher.BeginInvoke(() => _permission.ShowRefusal(ex.Reason));
            throw;
        }
    }

    private async Task<T> OpeningAsync<T>(Func<Task<T>> open)
    {
        _ = Dispatcher.BeginInvoke(_permission.ClearRefusal);
        try
        {
            return await open().ConfigureAwait(false);
        }
        catch (OpenRefusedException ex)
        {
            _ = Dispatcher.BeginInvoke(() => _permission.ShowRefusal(ex.Reason));
            throw;
        }
    }

    /// <summary>The ways to a commercial adapter on this PC, under the owner's permission file.</summary>
    internal static IReadOnlyList<IAdapterRoute> Routes()
    {
        string policyPath = OpenPolicyLocation.DefaultPath();
        var inventory = new BenchPortInventory();
        ClosedPolicyHostConfig Config() => ReaderConfig(policyPath, inventory);
        return
        [
            new BleRoute(() => BleConfig(policyPath)),
            new BluetoothRoute(inventory, Config),
            new UsbObdRoute(inventory, Config, new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)),
            CreateJ2534Route(policyPath),
        ];
    }

    private static J2534Route CreateJ2534Route(string policyPath) => new(
        () => new J2534HostConfig(
            ClosedPolicyCompositionMode.ApprovedCarReader,
            policyPath,
            new Win32J2534LibraryLoader(),
            InProcessEndpointLeaseRegistry.Shared,
            static () => DateTimeOffset.UtcNow,
            BuildId,
            "desktop-car"),
        new Win32J2534RegistryCatalog());

    private ClosedPolicyHostConfig ReaderConfig() => ReaderConfig(_policyPath, _inventory);

    internal static ClosedPolicyHostConfig ReaderConfig(string policyPath, IPnpPortInventoryProvider inventory) =>
        ClosedPolicyHostConfig.CreateCarReaderComposition(policyPath, inventory, new BenchSerialTransportFactory(), BuildId);

    internal static BleHostConfig BleConfig(string policyPath) => new(
        ClosedPolicyCompositionMode.ApprovedCarReader,
        policyPath,
        new WinRtBleInventory(),
        new WinRtBleGattLinkFactory(),
        InProcessEndpointLeaseRegistry.Shared,
        static () => DateTimeOffset.UtcNow,
        BuildId,
        "desktop-car")
    {
        Scanner = new WinRtBleScanner(),
    };

    internal void ReadThroughAdapter(string port) => ReadThrough($"the adapter on {port}", _bluetoothRoute, _bluetoothRoute.Reading(port));

    internal void ReadThroughUsbAdapter(string port) => ReadThrough($"the adapter on {port}", _usbRoute, _usbRoute.Reading(port));

    internal void ReadThroughBleAdapter(BleEndpoint endpoint) => ReadThrough("the Bluetooth LE adapter", _bleRoute, _bleRoute.Reading(endpoint));

    internal void ReadThroughJ2534(J2534Endpoint endpoint) => ReadThrough("the J2534 interface", _j2534Route, _j2534Route.Reading(endpoint));

    private void ReadThrough(string through, IAdapterRoute route, AdapterReading reading)
    {
        // A car of any make is read only through a way that looks for its protocol (ADR 0007).
        if (Car is not { } car || (car.IsBlocked && !(car.IsGeneric && route.FindsProtocolFor(car))))
        {
            _status.Text = "Choose a car whose connection type is confirmed first.";
            return;
        }

        ClearHost();
        var monitor = new AcquisitionMonitor(reading.Profile(car), transportFactory: null)
        {
            AsyncTransportFactory = token => OpeningAsync(() => reading.OpenAsync(token)),
        };
        monitor.StatusChanged += _ => ShowConnection();
        _monitor = monitor;
        _host.Content = monitor;
        _monitorCreated(monitor);
        _status.Text = $"Reading {car.Name} through {through}. Press Connect. Stop if any warning lamp appears.";
        ShowConnection();
    }

    private void ShowListener(CarProfile car)
    {
        var listener = new CarListenView(
            car,
            ReaderConfig,
            SelectedEndpoint,
            _openRecording);
        listener.ListeningChanged += listening =>
        {
            _cars.IsEnabled = _targets.IsEnabled = _ports.IsEnabled = _refresh.IsEnabled = _permission.IsEnabled = !listening;
            _banner.Visibility = listening ? Visibility.Visible : Visibility.Collapsed;
            _banner.Background = Brushes.Firebrick;
            _bannerText.Text = "LISTENING TO THE CAR. The listen-only board cannot transmit. Keep it parked. Press Stop before unplugging.";
            _linkChanged(listening ? CarLinkState.ListeningToCar : CarLinkState.None);
        };
        listener.Refused += _permission.ShowRefusal;
        _listener = listener;
        _host.Content = listener;
        _status.Text = "Parked car only: handbrake on, ignition on. Plug in the listen-only board, not the car reader. Keep the reader's ARM switch off.";
    }

    private ClosedPolicyEndpointDescriptor SelectedEndpoint()
    {
        string port = _ports.SelectedItem as string
            ?? throw new InvalidOperationException("Choose the board's port first.");
        return ClosedPolicyEndpointSelector.Select(_inventory, port, generation: 1).Require();
    }

    private void Detect()
    {
        try
        {
            _ports.ItemsSource = ClosedPolicyEndpointSelector
                .MapDescriptors(_inventory.ReadPresentPorts(), generation: 1)
                .Where(static d => d.Role == DeviceRole.UsbCaptureBridge)
                .OrderBy(static d => d.CurrentPort, StringComparer.Ordinal)
                .Select(static d => d.CurrentPort)
                .ToArray();
            _ports.SelectedIndex = _ports.Items.Count == 1 ? 0 : -1;
            _boardStatus.Text = _ports.Items.Count switch
            {
                0 => "No board detected. Plug it in and press Detect board.",
                1 => "One board detected.",
                _ => "More than one board is plugged in. Choose the port of the board connected to the car or bench.",
            };
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _boardStatus.Text = $"The device list could not be read: {ex.Message}";
        }
    }

    private CarReaderTransport OpenLink(CarReaderTarget target)
    {
        string port = Dispatcher.Invoke(() => _ports.SelectedItem as string)
            ?? throw new InvalidOperationException("Choose the car reader's port first.");
        return CarReaderTransport.Open(
            ReaderConfig(), target, ClosedPolicyEndpointSelector.Select(_inventory, port, generation: 1).Require(), ConnectionLimit);
    }

    private Wizard.KeepAwake? _awake;

    internal bool IsKeepingPcAwake => _awake is not null;

    /// <summary>A PC that goes to sleep cuts the link, so it stays awake while a car is connected. Call on the UI thread.</summary>
    internal void KeepPcAwake(bool keep)
    {
        if (keep)
        {
            _awake ??= new Wizard.KeepAwake();
        }
        else
        {
            _awake?.Dispose();
            _awake = null;
        }
    }

    private void ShowConnection()
    {
        bool connected = _monitor?.IsConnected == true;
        bool busy = connected || _monitor?.IsLifecycleActive == true;
        _cars.IsEnabled = _targets.IsEnabled = _ports.IsEnabled = _refresh.IsEnabled = _permission.IsEnabled = !busy;
        _banner.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        _banner.Background = Target == CarReaderTarget.Car ? Brushes.Firebrick : Brushes.SteelBlue;
        _bannerText.Text = Target == CarReaderTarget.Car
            ? CommercialAdapter
                ? "CAR CONNECTED through the adapter, which is asking the car questions. Keep it parked. Press Disconnect before unplugging."
                : "CAR CONNECTED. The reader is asking the car questions. Keep it parked. Press Disconnect before unplugging."
            : "PRETEND CAR CONNECTED. Values are invented, not from a vehicle.";
        KeepPcAwake(busy);
        _linkChanged(!connected ? CarLinkState.None
            : Target == CarReaderTarget.Car ? CarLinkState.ReadingCar : CarLinkState.ReadingPretendCar);
        if (connected && !_limit.IsEnabled)
        {
            _limit.Start();
        }
        else if (!connected)
        {
            _limit.Stop();
        }
    }
}
