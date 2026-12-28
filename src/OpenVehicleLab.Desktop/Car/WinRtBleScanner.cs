using System.IO;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;

namespace OpenVehicleLab.Desktop.Car;

/// <summary>Listens for Bluetooth LE devices nearby and asks each for its name. It connects to nothing.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal sealed class WinRtBleScanner : IBleScanner
{
    private const int MaxDevices = 500;
    private const string Failed = "This PC could not search for Bluetooth LE devices. Check that it has Bluetooth and that it is on.";

    public async Task<IReadOnlyList<BleSighting>> SearchAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        var seen = new Dictionary<ulong, BleSighting>();
        var stopped = new TaskCompletionSource<BluetoothError>(TaskCreationOptions.RunContinuationsAsynchronously);
        // Many adapters give their name only when asked, which is what the active mode does.
        var watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Active };
        watcher.Received += (_, heard) => Add(seen, heard);
        watcher.Stopped += (_, reason) => stopped.TrySetResult(reason.Error);
        try
        {
            watcher.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new IOException(Failed, ex);
        }

        try
        {
            Task first = await Task.WhenAny(stopped.Task, Task.Delay(duration, cancellationToken)).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (first == stopped.Task)
            {
                throw new IOException(Failed);
            }
        }
        finally
        {
            watcher.Stop();
        }

        lock (seen)
        {
            return [.. seen.Values];
        }
    }

    /// <summary>One device sends several messages, and the name and services may come in different ones.</summary>
    private static void Add(Dictionary<ulong, BleSighting> seen, BluetoothLEAdvertisementReceivedEventArgs heard)
    {
        bool isRandom = heard.BluetoothAddressType != BluetoothAddressType.Public;
        lock (seen)
        {
            if (!seen.TryGetValue(heard.BluetoothAddress, out BleSighting? known))
            {
                if (seen.Count >= MaxDevices)
                {
                    return;
                }

                known = new BleSighting(
                    heard.BluetoothAddress, isRandom, BleSighting.IsFixedAddress(heard.BluetoothAddress, isRandom), string.Empty, [], heard.RawSignalStrengthInDBm);
            }

            string name = heard.Advertisement.LocalName;
            seen[heard.BluetoothAddress] = known with
            {
                Name = string.IsNullOrWhiteSpace(name) ? known.Name : name,
                Services = [.. known.Services.Union(heard.Advertisement.ServiceUuids).Take(32)],
                SignalDbm = Math.Max(known.SignalDbm, heard.RawSignalStrengthInDBm),
            };
        }
    }
}
