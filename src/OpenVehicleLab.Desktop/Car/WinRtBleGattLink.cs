using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Foundation;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>Reads Windows' own list of paired LE devices. It never searches the air and never connects.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WinRtBleInventory : IBleAdapterInventoryProvider
{
    private const string AddressKey = "System.Devices.Aep.DeviceAddress";
    private const string PairedKey = "System.Devices.Aep.IsPaired";
    private const string ContainerKey = "System.Devices.ContainerId";
    private const string ArrivalKey = "{83DA6326-97A6-4088-9453-A1923F573B29} 102"; // DEVPKEY_Device_LastArrivalDate

    public async Task<IReadOnlyList<BleInventoryEntry>> ReadPairedAsync(CancellationToken cancellationToken)
    {
        // The pairing entry has the name and address. The time it was paired is only on the device entry.
        DeviceInformationCollection paired = await DeviceInformation
            .FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true), [AddressKey, PairedKey])
            .AsTask(cancellationToken).ConfigureAwait(false);
        DeviceInformationCollection nodes = await DeviceInformation
            .FindAllAsync("System.Devices.DeviceInstanceId:~<\"BTHLE\\DEV_\"", [ContainerKey, ArrivalKey], DeviceInformationKind.Device)
            .AsTask(cancellationToken).ConfigureAwait(false);

        ILookup<ulong, string?> stamps = nodes
            .Select(static n => (Address: BleAdapters.TryGetAddress(n.Id), Stamp: Stamp(n)))
            .Where(static n => n.Address is not null)
            .ToLookup(static n => n.Address!.Value, static n => n.Stamp);
        return
        [
            .. paired.Select(d =>
            {
                ulong address = ulong.TryParse(
                    Text(d, AddressKey)?.Replace(":", string.Empty, StringComparison.Ordinal),
                    System.Globalization.NumberStyles.AllowHexSpecifier,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out ulong parsed) ? parsed : 0;
                string?[] found = [.. stamps[address]];
                return new BleInventoryEntry(d.Id, address, d.Name, IsPaired(d), found is [var only] ? only : null);
            }),
        ];
    }

    /// <summary>Asks Windows about one device it already lists. It does not connect.</summary>
    public static async Task<bool> IsPairedAsync(string windowsId, CancellationToken cancellationToken) =>
        IsPaired(await DeviceInformation.CreateFromIdAsync(windowsId, [PairedKey]).AsTask(cancellationToken).ConfigureAwait(false));

    // Windows fills this in only when it is asked for by name; DeviceInformation.Pairing alone can wrongly say "no".
    private static bool IsPaired(DeviceInformation device) =>
        device.Properties.TryGetValue(PairedKey, out object? value) && value is true;

    private static string? Stamp(DeviceInformation node) =>
        node.Properties.TryGetValue(ArrivalKey, out object? value) && value is DateTimeOffset arrived
            ? $"{arrived.UtcTicks}/{Text(node, ContainerKey)}"
            : null;

    private static string? Text(DeviceInformation device, string key) =>
        device.Properties.TryGetValue(key, out object? value) ? value?.ToString() : null;
}

[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WinRtBleGattLinkFactory : IBleGattLinkFactory
{
    public IBleGattLink Create(BleEndpoint endpoint) => new WinRtBleGattLink(endpoint);
}

/// <summary>One Windows Bluetooth LE connection. A lost connection is final: nothing here ever connects again.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WinRtBleGattLink(BleEndpoint endpoint) : IBleGattLink
{
    private BluetoothLEDevice? _device;
    private GattSession? _session;
    private GattDeviceService[] _services = [];
    private GattCharacteristic? _notify;
    private GattCharacteristic? _write;
    private Action<byte[]>? _onChunk;
    private int _lost;
    private volatile bool _disposed;

    public event Action? Disconnected;

    // A write also carries 3 bytes of its own.
    public int MaxWriteBytes => Math.Max(BleGattElmTransport.MinimumWriteBytes, (_session?.MaxPduSize ?? 23) - 3);

    public bool IsConnected => !_disposed && _lost == 0 && _device?.ConnectionStatus == BluetoothConnectionStatus.Connected;

    public async Task<BlePeer> ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _device = await RunAsync(
            endpoint.IsFoundBySearch
                ? BluetoothLEDevice.FromBluetoothAddressAsync(
                    endpoint.Address, endpoint.IsRandomAddress ? BluetoothAddressType.Random : BluetoothAddressType.Public)
                : BluetoothLEDevice.FromIdAsync(endpoint.WindowsId),
            cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("Windows could not find the adapter. Search again, then try once more.");
        _session = await RunAsync(GattSession.FromDeviceIdAsync(_device.BluetoothDeviceId), cancellationToken).ConfigureAwait(false)
            ?? throw new IOException("Windows could not start a connection to the adapter.");
        _session.MaintainConnection = false;

        // Asking for the services is what makes Windows connect.
        GattDeviceServicesResult found = await RunAsync(
            _device.GetGattServicesAsync(BluetoothCacheMode.Uncached), cancellationToken).ConfigureAwait(false);
        _services = [.. found.Services ?? []];
        Require(found.Status);
        _device.ConnectionStatusChanged += OnConnectionStatusChanged;
        bool paired = !endpoint.IsFoundBySearch && await WinRtBleInventory.IsPairedAsync(_device.DeviceId, cancellationToken).ConfigureAwait(false);
        return new BlePeer(_device.BluetoothAddress, paired, [.. _services.Select(static s => s.Uuid)]);
    }

    public async Task SubscribeNotificationsAsync(BleGattProfile profile, Action<byte[]> onChunk, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_services.Where(s => s.Uuid == profile.Service).ToArray() is not [var service])
        {
            throw new IOException("The adapter's Bluetooth LE service was not found, or was found more than once.");
        }

        GattCharacteristic notify = await FindAsync(service, profile.Notify, cancellationToken).ConfigureAwait(false);
        GattCharacteristic write = profile.Write == profile.Notify
            ? notify
            : await FindAsync(service, profile.Write, cancellationToken).ConfigureAwait(false);
        bool canNotify = notify.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Notify);
        if ((!canNotify && !notify.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Indicate)) ||
            (write.CharacteristicProperties & (GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse)) == 0)
        {
            throw new IOException("The adapter's Bluetooth LE service does not work the way the app expects.");
        }

        _onChunk = onChunk;
        _notify = notify;
        notify.ValueChanged += OnValueChanged;
        Require(await RunAsync(
            notify.WriteClientCharacteristicConfigurationDescriptorAsync(canNotify
                ? GattClientCharacteristicConfigurationDescriptorValue.Notify
                : GattClientCharacteristicConfigurationDescriptorValue.Indicate),
            cancellationToken).ConfigureAwait(false));
        _write = write;
    }

    public async Task WriteChunkAsync(ReadOnlyMemory<byte> chunk, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        GattCharacteristic write = _write ?? throw new InvalidOperationException("The adapter is not ready.");
        if (_lost != 0)
        {
            throw new IOException("The Bluetooth LE adapter disconnected.");
        }

        // The confirmed kind reports a failed write, so it is used when the adapter has it.
        GattWriteOption option = write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
            ? GattWriteOption.WriteWithResponse
            : GattWriteOption.WriteWithoutResponse;
        Require(await RunAsync(write.WriteValueAsync(chunk.ToArray().AsBuffer(), option), cancellationToken).ConfigureAwait(false));
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return ValueTask.CompletedTask;
        }

        _disposed = true;
        if (_notify is not null)
        {
            _notify.ValueChanged -= OnValueChanged;
        }

        if (_device is not null)
        {
            _device.ConnectionStatusChanged -= OnConnectionStatusChanged;
        }

        // Windows drops the connection when the last of these is released.
        foreach (GattDeviceService service in _services)
        {
            service.Dispose();
        }

        _session?.Dispose();
        _device?.Dispose();
        return ValueTask.CompletedTask;
    }

    private static async Task<GattCharacteristic> FindAsync(GattDeviceService service, Guid id, CancellationToken cancellationToken)
    {
        GattCharacteristicsResult found = await RunAsync(
            service.GetCharacteristicsForUuidAsync(id, BluetoothCacheMode.Uncached), cancellationToken).ConfigureAwait(false);
        Require(found.Status);
        return found.Characteristics is [var only]
            ? only
            : throw new IOException("The adapter's Bluetooth LE service does not work the way the app expects.");
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args) =>
        _onChunk?.Invoke(args.CharacteristicValue.ToArray());

    private void OnConnectionStatusChanged(BluetoothLEDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected && Interlocked.Exchange(ref _lost, 1) == 0)
        {
            Disconnected?.Invoke();
        }
    }

    private static void Require(GattCommunicationStatus status)
    {
        if (status != GattCommunicationStatus.Success)
        {
            throw new IOException(status switch
            {
                GattCommunicationStatus.Unreachable => "The adapter could not be reached. Check that it has power and is in range.",
                GattCommunicationStatus.AccessDenied => "Windows did not allow the app to use the adapter. Another app may be using it, or the adapter wants to be paired.",
                _ => "The adapter gave a Bluetooth error. If it needs a PIN, it must be paired in Windows.",
            });
        }
    }

    /// <summary>Windows reports Bluetooth faults as many kinds of exception. Here they all mean the link failed.</summary>
    private static async Task<T> RunAsync<T>(IAsyncOperation<T> operation, CancellationToken cancellationToken)
    {
        try
        {
            return await operation.AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            throw new IOException($"Windows Bluetooth reported an error (0x{ex.HResult:X8}).", ex);
        }
    }
}
