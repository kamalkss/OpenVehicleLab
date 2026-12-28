using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>One plugged-in USB serial device that may be an OBD-II adapter, and why it can or cannot be used.</summary>
public sealed record UsbObdAdapterChoice(string PortName, OpenDenialReason Problem)
{
    public bool CanConnect => Problem == OpenDenialReason.None;

    public string Description => $"{PortName}  (" + Problem switch
    {
        OpenDenialReason.None => "USB serial device with a serial number",
        OpenDenialReason.IdentityUnavailable => "no USB serial number, so it cannot be told apart from another one: cannot be used",
        OpenDenialReason.ArrivalUnavailable => "Windows did not report when it was plugged in: cannot be used",
        _ => "its serial number or port appears more than once: cannot be used",
    } + ")";
}

/// <summary>What a USB adapter said about itself, and the speed at which it answered.</summary>
public sealed record UsbObdAdapterCheck(AdapterCheck Adapter, int BaudRate);

/// <summary>Finds and checks commercial USB OBD-II adapters. Finding opens nothing.</summary>
public static class UsbObdAdapters
{
    public const int DefaultBaudRate = 115200;

    /// <summary>A wrong speed gives silence or noise, so the first question waits less than the others.</summary>
    private static readonly TimeSpan BannerTimeout = TimeSpan.FromSeconds(3);

    /// <summary>The only computer-to-adapter speeds ever tried, in this order. This is not the speed of the car's network.</summary>
    public static IReadOnlyList<int> BaudRates { get; } = Array.AsReadOnly([DefaultBaudRate, 38400, 500000, 2000000]);

    /// <summary>Every present USB serial device except our own board. A serial cable of any kind looks the same here.</summary>
    public static IReadOnlyList<UsbObdAdapterChoice> List(IPnpPortInventoryProvider inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        IReadOnlyList<PnpPortInventoryEntry> present = inventory.ReadPresentPorts();
        var moment = new Snapshot(present);
        return
        [
            .. ClosedPolicyEndpointSelector.MapUsbObdDescriptors(present, generation: 1)
                .Where(static d => d.Role == DeviceRole.UsbObdAdapter)
                .Select(static d => d.CurrentPort)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(port => new UsbObdAdapterChoice(port, ClosedPolicyEndpointSelector.SelectUsbObd(moment, port, 1).FailureReason)),
        ];
    }

    /// <summary>
    /// Tries each reviewed speed until the adapter says its name, then asks about its chip, voltage and timing.
    /// Every try is a new, separately authorized open that is closed again. Nothing is asked of the car.
    /// </summary>
    /// <param name="open">Opens the adapter-check link at the given speed.</param>
    /// <exception cref="UnauthorizedAccessException">An open was refused. No other speed is tried.</exception>
    /// <exception cref="IOException">No adapter answered at any speed, or it stopped answering after it had said its name.</exception>
    public static async Task<UsbObdAdapterCheck> CheckAsync(
        Func<int, IElmTextTransport> open,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(open);
        foreach (int baudRate in BaudRates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IElmTextTransport link;
            try
            {
                link = open(baudRate);
            }
            catch (Exception ex) when (baudRate != DefaultBaudRate && ex is ArgumentOutOfRangeException or IOException)
            {
                continue; // This cable cannot run at this speed.
            }

            await using (link)
            {
                string name;
                try
                {
                    name = await IdentifyAsync(link, timeout ?? BannerTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    continue;
                }

                return new UsbObdAdapterCheck(
                    await BluetoothAdapters.DescribeAsync(link, name, askChip: true, timeout, cancellationToken).ConfigureAwait(false),
                    baudRate);
            }
        }

        throw new IOException("No ELM327/STN adapter answered on this port at any known speed. Check that it is plugged into the car's socket and has power.");
    }

    // Noise from a try at the wrong speed can still be in the adapter and spoil the first command, so an answer that
    // makes no sense gets one more try at the same speed. Silence does not.
    private static async Task<string> IdentifyAsync(IElmTextTransport link, TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            return await BluetoothAdapters.IdentifyAsync(link, cancellationToken, timeout).ConfigureAwait(false);
        }
        catch (BluetoothAdapters.UnknownAnswerException)
        {
            return await BluetoothAdapters.IdentifyAsync(link, cancellationToken, timeout).ConfigureAwait(false);
        }
    }

    /// <summary>One reading of the device list, so every row is judged against the same moment.</summary>
    private sealed class Snapshot(IReadOnlyList<PnpPortInventoryEntry> present) : IPnpPortInventoryProvider
    {
        public IReadOnlyList<PnpPortInventoryEntry> ReadPresentPorts() => present;
    }
}
