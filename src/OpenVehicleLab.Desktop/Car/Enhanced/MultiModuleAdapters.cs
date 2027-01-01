using System.Collections.Immutable;
using System.IO;
using System.Runtime.Versioning;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Adapters.Wire.Enhanced;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>The adapters a G4 reading can use: Bluetooth LE, USB and J2534. Searching connects to nothing.</summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class MultiModuleAdapters
{
    public static async Task<IReadOnlyList<MultiModuleAdapter>> SearchAsync(
        BleRoute? ble, UsbObdRoute? usb, J2534Route? j2534, CancellationToken cancellationToken)
    {
        var found = new List<(bool Likely, MultiModuleAdapter Adapter)>();
        List<Exception> failed = [];
        if (ble is not null)
        {
            await TryAsync(async () => found.AddRange((await ble.FindAsync(cancellationToken)).Choices
                .Where(static c => c.CanConnect)
                .Select(c => (BleAdapters.HasAdapterName(c.Name), new MultiModuleAdapter(
                    $"Bluetooth LE: {c.Name}",
                    () => ForG4(ble.Permission(c), OpenScope.G4BleEnhancedRead),
                    async (family, baud, limit, token) => await ElmAsync(
                        await ble.OpenModuleReadAsync(c.Endpoint!, limit, token), family, baud, limit, token),
                    ElmConnectionProfile.CreateBleAdapter,
                    async (definition, baud, limit, token) => await SensorsAsync(
                        await ble.OpenModuleReadAsync(c.Endpoint!, limit, token), definition, baud, limit, token),
                    async (definition, signal, baud, limit, token) => await TrialAsync(
                        await ble.OpenModuleReadAsync(c.Endpoint!, limit, token), definition, signal, baud, limit, token))))), failed);
        }

        if (usb is not null)
        {
            await TryAsync(() =>
            {
                found.AddRange(usb.Find().Where(static c => c.CanConnect).Select(c => (false, new MultiModuleAdapter(
                    $"USB on {c.PortName}",
                    () => ForG4(usb.Permission(c), OpenScope.G4UsbObdEnhancedRead),
                    (family, baud, limit, token) => ElmAsync(usb.OpenModuleRead(c.PortName, limit), family, baud, limit, token),
                    ElmConnectionProfile.CreateUsbObdAdapter,
                    (definition, baud, limit, token) => SensorsAsync(
                        usb.OpenModuleRead(c.PortName, limit), definition, baud, limit, token),
                    (definition, signal, baud, limit, token) => TrialAsync(
                        usb.OpenModuleRead(c.PortName, limit), definition, signal, baud, limit, token)))));
                return Task.CompletedTask;
            }, failed);
        }

        if (j2534 is not null)
        {
            await TryAsync(async () => found.AddRange((await j2534.FindAsync(cancellationToken))
                .Where(static d => d.CanConnect)
                .Select(d => (false, new MultiModuleAdapter(
                    $"J2534: {d.Vendor} {d.Name}",
                    () => ForG4(j2534.Permission(d), OpenScope.G4EnhancedRead),
                    (family, baud, limit, _) => Task.FromResult<IModuleFaultReader>(
                        new J2534EnhancedLinkReader(j2534.OpenModuleRead(d.Endpoint, family, baud, limit))),
                    ElmConnectionProfile.CreateJ2534Adapter,
                    (definition, baud, limit, _) => Task.FromResult<ISensorReader>(
                        new J2534EnhancedLinkReader(j2534.OpenSensorRead(d.Endpoint, definition, baud, limit))),
                    (definition, signal, baud, limit, _) => Task.FromResult<ITrialReader>(
                        new J2534EnhancedLinkReader(j2534.OpenTrialRead(d.Endpoint, definition, signal, baud, limit))))))), failed);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // One way that does not work, for example with Bluetooth off, does not spoil the others.
        return found.Count == 0 && failed.Count > 0
            ? throw new IOException(string.Join(' ', failed.Select(static e => e.Message)))
            : [.. found.OrderByDescending(static f => f.Likely).Select(static f => f.Adapter)];
    }

    private static async Task TryAsync(Func<Task> search, List<Exception> failed)
    {
        try
        {
            await search();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            failed.Add(ex);
        }
    }

    private static PermissionRequest? ForG4(PermissionRequest? request, OpenScope scope) =>
        request is null ? null : request with { Scopes = ImmutableArray.Create(scope) };

    private static async Task<IModuleFaultReader> ElmAsync(
        IElmTextTransport link, CarBrandFamily family, uint baud, TimeSpan limit, CancellationToken cancellationToken) =>
        new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForListedFaultsAsync(
            link, family, limit, new ElmEnhancedReadOptions { CanBaud = baud }, cancellationToken));

    private static async Task<ISensorReader> SensorsAsync(
        IElmTextTransport link, VehicleDefinitionValidationResult definition, uint baud, TimeSpan limit,
        CancellationToken cancellationToken) =>
        new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartAsync(
            link, definition, limit, new ElmEnhancedReadOptions { CanBaud = baud }, cancellationToken));

    private static async Task<ITrialReader> TrialAsync(
        IElmTextTransport link, VehicleDefinitionValidationResult definition, string signalId, uint baud, TimeSpan limit,
        CancellationToken cancellationToken) =>
        new ElmEnhancedLinkReader(await ElmEnhancedReadExecutor.StartForTrialAsync(
            link, definition, signalId, limit, new ElmEnhancedReadOptions { CanBaud = baud }, cancellationToken));
}
