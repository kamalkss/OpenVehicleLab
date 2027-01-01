using System.Collections.Immutable;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>One way to reach a commercial adapter. The wizard and the manual screens use the same three.</summary>
internal interface IAdapterRoute
{
    /// <summary>Shown to the person, for example "Bluetooth LE".</summary>
    string Name { get; }

    /// <summary>Finds adapters. It connects to nothing and opens nothing.</summary>
    Task<AdapterSearch> SearchAsync(CancellationToken cancellationToken);

    /// <summary>A car whose protocol is unknown may be read this way, because the app looks for it (ADR 0006).</summary>
    bool FindsProtocolFor(CarProfile car) => false;
}

/// <param name="HiddenCount">Nearby devices that gave no name and do not look like an adapter.</param>
internal sealed record AdapterSearch(IReadOnlyList<FoundAdapter> Found, int HiddenCount = 0);

/// <summary>One device a search found, with what can be done with it.</summary>
/// <param name="Permission">What it needs. It can throw <see cref="OpenRefusedException"/> when the device has gone.</param>
/// <param name="CheckAsync">Connects, asks the adapter about itself and disconnects. Nothing is asked of the car. It is measured in the given notes.</param>
internal sealed record FoundAdapter(
    string Name,
    string Description,
    bool CanConnect,
    bool LooksLikeAdapter,
    Func<PermissionRequest?> Permission,
    Func<CheckNotes, CancellationToken, Task<AdapterCheck>> CheckAsync,
    AdapterReading? Reading);

/// <summary>What is learned while an adapter is checked. It is also there when the check fails.</summary>
internal sealed class CheckNotes
{
    public ElmLinkMeter Meter { get; } = new();

    /// <summary>The Bluetooth LE service or the USB speed in use.</summary>
    public string? Detail { get; set; }
}

/// <summary>How the car is read through one adapter.</summary>
internal sealed record AdapterReading(
    Func<CarProfile, ElmConnectionProfile> Profile, Func<CancellationToken, Task<IElmTextTransport>> OpenAsync);

[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class BleRoute(Func<BleHostConfig> config) : IAdapterRoute
{
    public static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(2);
    private static readonly ImmutableArray<OpenScope> Purposes = [OpenScope.G3BleAdapter, OpenScope.G3BleRead];

    public string Name => "Bluetooth LE";

    public bool FindsProtocolFor(CarProfile car) => car.CanDetectProtocol;

    public Task<BleSearchResult> FindAsync(CancellationToken cancellationToken)
    {
        BleHostConfig host = config();
        IBleScanner scanner = host.Scanner ?? throw new InvalidOperationException("This build cannot search for adapters.");
        return Task.Run(() => BleAdapters.SearchAsync(host.Inventory, scanner, SearchTime, cancellationToken), cancellationToken);
    }

    public async Task<AdapterSearch> SearchAsync(CancellationToken cancellationToken)
    {
        BleSearchResult found = await FindAsync(cancellationToken).ConfigureAwait(false);
        return new AdapterSearch(
            [
                .. found.Choices.Where(static c => c.CanConnect || c.LooksLikeAdapter).Select(c => new FoundAdapter(
                    c.Name, c.Description, c.CanConnect, c.LooksLikeAdapter, () => Permission(c), (notes, token) => CheckAsync(c.Endpoint, token, notes), Reading(c.Endpoint))),
            ],
            found.HiddenCount);
    }

    public PermissionRequest? Permission(BleAdapterChoice? choice) =>
        choice is { CanConnect: true, Endpoint.DeviceIdentity: { } identity }
            ? new PermissionRequest(choice.Name, DeviceRole.BluetoothLeGatt, identity, config().BuildId, Purposes)
            : null;

    public Task<AdapterCheck> CheckAsync(BleEndpoint endpoint, CancellationToken cancellationToken, CheckNotes? notes = null) => Task.Run(
        async () =>
        {
            notes ??= new CheckNotes();
            BleGattElmTransport opened = await BleGattElmTransport
                .OpenAdapterAsync(config(), endpoint, CheckLimit, cancellationToken).ConfigureAwait(false);
            await using IElmTextTransport link = notes.Meter.Watch(opened);
            notes.Detail = $"service {opened.ServiceName}";
            return await BleAdapters.CheckAsync(link, cancellationToken).ConfigureAwait(false);
        },
        cancellationToken);

    public AdapterReading Reading(BleEndpoint endpoint) => new(
        ElmConnectionProfile.CreateBleAdapter,
        async token => await BleGattElmTransport.OpenReadAsync(config(), endpoint, CarLiveView.ConnectionLimit, token).ConfigureAwait(false));

    /// <summary>A link for reading other modules. It needs its own permission (gate G4).</summary>
    public async Task<IElmTextTransport> OpenModuleReadAsync(BleEndpoint endpoint, TimeSpan duration, CancellationToken cancellationToken) =>
        await BleGattElmTransport.OpenEnhancedReadAsync(config(), endpoint, duration, cancellationToken).ConfigureAwait(false);
}

[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class J2534Route(Func<J2534HostConfig> config, IJ2534DriverCatalog catalog) : IAdapterRoute
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(1);
    private static readonly ImmutableArray<OpenScope> Purposes = [OpenScope.G3J2534Adapter, OpenScope.G3J2534Read];

    public string Name => "J2534 Pass-Thru";

    public bool FindsProtocolFor(CarProfile car) => car.IsGeneric;

    /// <summary>The installed drivers. Nothing is loaded, so no interface is touched.</summary>
    public Task<IReadOnlyList<J2534DriverEntry>> FindAsync(CancellationToken cancellationToken) =>
        Task.Run(() => J2534Adapters.List(catalog), cancellationToken).WaitAsync(cancellationToken);

    // A driver being installed says nothing about an interface being plugged in, so none "looks like" one here.
    public async Task<AdapterSearch> SearchAsync(CancellationToken cancellationToken) => new(
        [
            .. (await FindAsync(cancellationToken).ConfigureAwait(false)).Select(d => new FoundAdapter(
                $"{d.Vendor} {d.Name}",
                d.Description,
                d.CanConnect,
                LooksLikeAdapter: false,
                () => Permission(d),
                (notes, token) => CheckAsync(d.Endpoint, token, notes),
                d.CanConnect ? Reading(d.Endpoint) : null)),
        ]);

    public PermissionRequest? Permission(J2534DriverEntry? driver) =>
        driver is { CanConnect: true, Endpoint.DeviceIdentity: { } identity }
            ? new PermissionRequest($"J2534 {driver.Vendor} {driver.Name}", DeviceRole.J2534PassThru, identity, config().BuildId, Purposes)
            : null;

    public Task<AdapterCheck> CheckAsync(J2534Endpoint endpoint, CancellationToken cancellationToken, CheckNotes? notes = null)
    {
        if (notes is not null)
        {
            notes.Detail = $"J2534 {endpoint.Version}";
        }

        return J2534Adapters.CheckAsync(config(), endpoint, CheckLimit, cancellationToken);
    }

    public AdapterReading Reading(J2534Endpoint endpoint) => new(
        ElmConnectionProfile.CreateJ2534Adapter,
        async token => await J2534ReadOnlyTransport.OpenReadAsync(config(), endpoint, CarLiveView.ConnectionLimit, token).ConfigureAwait(false));

    /// <summary>An executor for reading other modules. It needs its own permission (gate G4).</summary>
    public EnhancedReadExecutor OpenModuleRead(
        J2534Endpoint endpoint, CarBrandFamily family, uint canBaud, TimeSpan duration) =>
        EnhancedReadExecutor.OpenForListedFaults(config(), endpoint, family, duration, new EnhancedReadOptions(canBaud));

    public EnhancedReadExecutor OpenSensorRead(
        J2534Endpoint endpoint, VehicleDefinitionValidationResult definition, uint canBaud, TimeSpan duration) =>
        EnhancedReadExecutor.Open(config(), endpoint, definition, duration, new EnhancedReadOptions(canBaud));

    public EnhancedReadExecutor OpenTrialRead(
        J2534Endpoint endpoint, VehicleDefinitionValidationResult definition, string signalId, uint canBaud, TimeSpan duration) =>
        EnhancedReadExecutor.OpenForTrial(config(), endpoint, definition, signalId, duration, new EnhancedReadOptions(canBaud));
}

/// <param name="search">For tests: the devices Windows reports instead of a real search.</param>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class BluetoothRoute(
    IPnpPortInventoryProvider inventory,
    Func<ClosedPolicyHostConfig> config,
    Func<IReadOnlyList<BluetoothDeviceSeen>>? search = null) : IAdapterRoute
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(1);
    private static readonly ImmutableArray<OpenScope> Purposes = [OpenScope.G3BluetoothAdapter, OpenScope.G3BluetoothRead];

    public string Name => "Bluetooth";

    /// <summary>Windows cannot stop this search halfway. When cancelled, its result is ignored.</summary>
    public Task<IReadOnlyList<BluetoothAdapterChoice>> FindAsync(CancellationToken cancellationToken) => Task.Run(
        () => BluetoothAdapters.Match((search ?? BluetoothDeviceReader.Search)(), inventory.ReadPresentPorts()), cancellationToken)
        .WaitAsync(cancellationToken);

    public async Task<AdapterSearch> SearchAsync(CancellationToken cancellationToken) => new(
        [
            .. (await FindAsync(cancellationToken).ConfigureAwait(false))
                .Where(static c => c.CanConnect || BleAdapters.HasAdapterName(c.Name))
                .Select(c => new FoundAdapter(
                    c.Name,
                    c.Description,
                    c.CanConnect,
                    BleAdapters.HasAdapterName(c.Name),
                    () => Permission(c),
                    (notes, token) => CheckAsync(c.PortName!, token, notes),
                    c.PortName is { } port ? Reading(port) : null)),
        ]);

    /// <exception cref="OpenRefusedException">The adapter's port has gone.</exception>
    public PermissionRequest? Permission(BluetoothAdapterChoice? choice) =>
        choice is { CanConnect: true, PortName: { } port } && Endpoint(port).DeviceInstanceId is { } identity
            ? new PermissionRequest(choice.Name, DeviceRole.BluetoothSerial, identity, config().BuildId, Purposes)
            : null;

    public Task<AdapterCheck> CheckAsync(string port, CancellationToken cancellationToken, CheckNotes? notes = null) => Task.Run(
        async () =>
        {
            await using IElmTextTransport link = (notes ?? new CheckNotes()).Meter.Watch(
                CarReaderTransport.OpenBluetoothAdapter(config(), Endpoint(port), CheckLimit));
            return await BluetoothAdapters.CheckAsync(link, cancellationToken).ConfigureAwait(false);
        },
        cancellationToken);

    public AdapterReading Reading(string port) => new(
        ElmConnectionProfile.CreateBluetoothAdapter,
        _ => Task.FromResult<IElmTextTransport>(CarReaderTransport.OpenBluetoothRead(config(), Endpoint(port), CarLiveView.ConnectionLimit)));

    private ClosedPolicyEndpointDescriptor Endpoint(string port) =>
        ClosedPolicyEndpointSelector.Select(inventory, port, generation: 1).Require();
}

/// <param name="speeds">The speed each port answered at when checked, so that reading uses the same one.</param>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class UsbObdRoute(
    IPnpPortInventoryProvider inventory, Func<ClosedPolicyHostConfig> config, IDictionary<string, int> speeds) : IAdapterRoute
{
    private static readonly TimeSpan CheckLimit = TimeSpan.FromMinutes(1);
    private static readonly ImmutableArray<OpenScope> Purposes = [OpenScope.G3UsbObdAdapter, OpenScope.G3UsbObdRead];

    public string Name => "USB";

    public bool FindsProtocolFor(CarProfile car) => car.CanDetectProtocol;

    public IReadOnlyList<UsbObdAdapterChoice> Find() => UsbObdAdapters.List(inventory);

    // Windows cannot tell an adapter from another USB serial cable, so none of these "looks like" an adapter.
    public Task<AdapterSearch> SearchAsync(CancellationToken cancellationToken) => Task.Run(
        () => new AdapterSearch(
            [
                .. Find().Select(c => new FoundAdapter(
                    $"USB adapter on {c.PortName}",
                    c.Description,
                    c.CanConnect,
                    LooksLikeAdapter: false,
                    () => Permission(c),
                    (notes, token) => CheckAsync(c.PortName, token, notes),
                    Reading(c.PortName))),
            ]),
        cancellationToken);

    /// <exception cref="OpenRefusedException">The adapter has gone.</exception>
    public PermissionRequest? Permission(UsbObdAdapterChoice? choice) =>
        choice is { CanConnect: true, PortName: { } port } && Endpoint(port).DeviceInstanceId is { } identity
            ? new PermissionRequest($"USB adapter on {port}", DeviceRole.UsbObdAdapter, identity, config().BuildId, Purposes)
            : null;

    public async Task<AdapterCheck> CheckAsync(string port, CancellationToken cancellationToken, CheckNotes? notes = null)
    {
        notes ??= new CheckNotes();
        lock (speeds)
        {
            speeds.Remove(port);
        }

        UsbObdAdapterCheck check = await Task.Run(
            () => UsbObdAdapters.CheckAsync(
                speed => notes.Meter.Watch(CarReaderTransport.OpenUsbObdAdapter(config(), Endpoint(port), CheckLimit, speed)), cancellationToken),
            cancellationToken).ConfigureAwait(false);
        lock (speeds)
        {
            speeds[port] = check.BaudRate;
        }

        notes.Detail = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{check.BaudRate} baud");

        return check.Adapter;
    }

    /// <summary>A link for reading other modules. It needs its own permission (gate G4).</summary>
    public IElmTextTransport OpenModuleRead(string port, TimeSpan duration) => CarReaderTransport.OpenUsbObdEnhancedRead(
        config(), Endpoint(port), duration, speeds.TryGetValue(port, out int speed) ? speed : UsbObdAdapters.DefaultBaudRate);

    public AdapterReading Reading(string port) => new(ElmConnectionProfile.CreateUsbObdAdapter, _ =>
    {
        int speed;
        lock (speeds)
        {
            speed = speeds.TryGetValue(port, out int known) ? known : UsbObdAdapters.DefaultBaudRate;
        }

        return Task.FromResult<IElmTextTransport>(
            CarReaderTransport.OpenUsbObdRead(config(), Endpoint(port), CarLiveView.ConnectionLimit, speed));
    });

    private ClosedPolicyEndpointDescriptor Endpoint(string port) =>
        ClosedPolicyEndpointSelector.SelectUsbObd(inventory, port, generation: 1).Require();
}
