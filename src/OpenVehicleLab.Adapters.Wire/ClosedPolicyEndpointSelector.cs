using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Adapters.Wire;

public sealed record ClosedPolicySelectionResult(
    bool IsFound,
    ClosedPolicyEndpointDescriptor? Descriptor,
    OpenDenialReason FailureReason,
    string FailureMessage)
{
    /// <summary>The device that was found.</summary>
    /// <exception cref="OpenRefusedException">It was not found or cannot be used.</exception>
    public ClosedPolicyEndpointDescriptor Require() =>
        IsFound && Descriptor is not null ? Descriptor : throw new OpenRefusedException(FailureReason, FailureMessage);
}

public sealed record ClosedPolicyResolutionResult(
    bool IsAllowed,
    OpenDecision Decision,
    ClosedPolicyEndpointDescriptor? Descriptor)
{
    public OpenDenialReason Reason => Decision.Reason;
    public string Message => Decision.Message;
}

/// <summary>
/// Shared closed-policy PnP endpoint selector and pre-open re-validator for CLI and Desktop.
/// Pure over <see cref="IPnpPortInventoryProvider"/>: never opens or probes any serial port.
/// </summary>
public static partial class ClosedPolicyEndpointSelector
{
    private static readonly string[] UartBridgeHardwareTokens =
    [
        "CH343",
        "CH340",
        "CH341",
        "CP210",
        "FT232",
        "USB-SERIAL",
        "UART BRIDGE",
    ];

    // Whole vendors: these companies' serial chips come under many product numbers, and none is our own board's native USB.
    private static readonly string[] UartBridgeVendors =
    [
        "VID_1A86", // WCH (CH340, CH343, CH9102)
        "VID_10C4", // Silicon Labs (CP210x)
        "VID_0403", // FTDI
        "VID_067B", // Prolific
    ];

    private const string EspressifVendor = "VID_303A";
    private const string FtdiPortPrefix = @"FTDIBUS\";

    public static IReadOnlyList<EndpointSnapshot> MapSnapshots(IEnumerable<PnpPortInventoryEntry> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return [.. devices.Select(d => ToSnapshot(d, usbObd: false))];
    }

    public static IReadOnlyList<ClosedPolicyEndpointDescriptor> MapDescriptors(
        IEnumerable<PnpPortInventoryEntry> devices,
        long generation)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return [.. devices.Select(d => ToDescriptor(d, generation, usbObd: false))];
    }

    /// <summary>The instance id when it is <c>USB\VID_xxxx&amp;PID_xxxx\&lt;serial&gt;</c> with a real serial; otherwise null.</summary>
    public static string? TryGetUsbSerialIdentity(string instanceId)
    {
        ArgumentNullException.ThrowIfNull(instanceId);
        return IsUsbDeviceWithSerial(instanceId) ? instanceId : null;
    }

    public static bool IsUartBridge(PnpPortInventoryEntry device)
    {
        ArgumentNullException.ThrowIfNull(device);

        if (!string.IsNullOrWhiteSpace(device.HardwareDescription))
        {
            foreach (string token in UartBridgeHardwareTokens)
            {
                if (device.HardwareDescription.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return UartBridgeVendors.Any(vendor => IsFromVendor(device, vendor));
    }

    // A plain device's parent is only the hub it is plugged into, so the parent counts just for ports that are part of it.
    private static bool IsFromVendor(PnpPortInventoryEntry device, string vendor) =>
        device.InstanceId.Contains(vendor, StringComparison.OrdinalIgnoreCase) ||
        ((IsUsbInterface(device.InstanceId) || IsFtdiPort(device.InstanceId)) &&
            device.ParentInstanceId?.Contains(vendor, StringComparison.OrdinalIgnoreCase) == true);

    private static bool IsFtdiPort(string instanceId) =>
        instanceId.StartsWith(FtdiPortPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What the device looks like. Under the USB OBD-II scopes, and only there, a serial cable counts as an adapter
    /// instead of a log bridge; our own board never does.
    /// </summary>
    private static DeviceRole RoleOf(PnpPortInventoryEntry device, bool usbObd)
    {
        if (BluetoothAdapters.IsBluetoothPort(device.InstanceId))
        {
            return DeviceRole.BluetoothSerial;
        }

        if (usbObd && !IsFromVendor(device, EspressifVendor) &&
            (IsFtdiPort(device.InstanceId) || device.InstanceId.StartsWith(@"USB\", StringComparison.OrdinalIgnoreCase)))
        {
            return DeviceRole.UsbObdAdapter;
        }

        return IsUartBridge(device) ? DeviceRole.UartLogBridge : DeviceRole.UsbCaptureBridge;
    }

    /// <summary>Every present port as the USB OBD-II route sees it. Nothing is opened.</summary>
    public static IReadOnlyList<ClosedPolicyEndpointDescriptor> MapUsbObdDescriptors(
        IEnumerable<PnpPortInventoryEntry> devices,
        long generation)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return [.. devices.Select(d => ToDescriptor(d, generation, usbObd: true))];
    }

    /// <summary>
    /// Selects a commercial USB OBD-II adapter for the USB OBD scopes. It needs a real USB serial number and an
    /// arrival time. <see cref="Select"/> still refuses every serial cable, for every other scope.
    /// </summary>
    public static ClosedPolicySelectionResult SelectUsbObd(
        IPnpPortInventoryProvider inventory,
        string portName,
        long generation)
    {
        ClosedPolicySelectionResult result = SelectCore(inventory, portName, generation, usbObd: true);
        if (!result.IsFound || result.Descriptor is not { } selected)
        {
            return result;
        }

        return selected.Role != DeviceRole.UsbObdAdapter
            ? new ClosedPolicySelectionResult(false, selected, OpenDenialReason.RoleMismatch, "The selected port is not a USB OBD-II adapter.")
            : string.IsNullOrWhiteSpace(selected.ArrivalStamp)
                ? new ClosedPolicySelectionResult(false, selected, OpenDenialReason.ArrivalUnavailable, "Windows did not report when this adapter arrived, so a replug could not be detected.")
                : result;
    }

    public static ClosedPolicySelectionResult Select(
        IPnpPortInventoryProvider inventory,
        string portName,
        long generation) =>
        SelectCore(inventory, portName, generation, usbObd: false);

    private static ClosedPolicySelectionResult SelectCore(
        IPnpPortInventoryProvider inventory,
        string portName,
        long generation,
        bool usbObd)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (string.IsNullOrWhiteSpace(portName))
        {
            return new ClosedPolicySelectionResult(
                IsFound: false,
                Descriptor: null,
                OpenDenialReason.EndpointNotFound,
                "A port name must be specified.");
        }

        IReadOnlyList<PnpPortInventoryEntry> entries;
        try
        {
            entries = inventory.ReadPresentPorts();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return new ClosedPolicySelectionResult(
                IsFound: false,
                Descriptor: null,
                OpenDenialReason.EndpointListUnavailable,
                "The list of present devices could not be read.");
        }

        ClosedPolicyEndpointDescriptor[] all = [.. entries.Select(e => ToDescriptor(e, generation, usbObd))];
        ClosedPolicyEndpointDescriptor[] named = [.. all.Where(d => string.Equals(d.CurrentPort, portName, StringComparison.OrdinalIgnoreCase))];
        if (named.Length == 0)
        {
            return new ClosedPolicySelectionResult(false, null, OpenDenialReason.EndpointNotFound, "The selected port is not currently present.");
        }

        if (named.Length > 1)
        {
            return new ClosedPolicySelectionResult(false, null, OpenDenialReason.EndpointAmbiguous, "More than one endpoint claims the selected port.");
        }

        ClosedPolicyEndpointDescriptor selected = named[0];
        if (selected.Role == DeviceRole.UartLogBridge)
        {
            return new ClosedPolicySelectionResult(false, selected, OpenDenialReason.LogOnlyEndpoint, "The selected endpoint is a UART log bridge (e.g. CH343), not a capture endpoint.");
        }

        if (string.IsNullOrWhiteSpace(selected.DeviceInstanceId))
        {
            return new ClosedPolicySelectionResult(false, selected, OpenDenialReason.IdentityUnavailable, "The selected endpoint exposes no USB serial number.");
        }

        if (all.Count(d => string.Equals(d.DeviceInstanceId, selected.DeviceInstanceId, StringComparison.OrdinalIgnoreCase)) > 1)
        {
            return new ClosedPolicySelectionResult(false, selected, OpenDenialReason.EndpointAmbiguous, "The selected device instance appears on more than one port.");
        }

        return new ClosedPolicySelectionResult(true, selected, OpenDenialReason.None, string.Empty);
    }

    public static ClosedPolicyResolutionResult RevalidateAndAuthorize(
        OpenPolicy policy,
        OpenScope scope,
        string buildId,
        DateTimeOffset nowUtc,
        ClosedPolicyEndpointDescriptor selected,
        IPnpPortInventoryProvider inventory,
        TimeSpan requiredDuration,
        long nextGeneration)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(inventory);

        if (scope == OpenScope.G2Reserved)
        {
            return Denied(OpenDenialReason.ScopeNotGranted, "G2 vehicle composition requires a distinct G2 profile and explicit owner approval.");
        }

        if (!policy.IsLoaded)
        {
            return Denied(policy.Failure, policy.FailureMessage);
        }

        if (selected.Role == DeviceRole.UartLogBridge)
        {
            return Denied(OpenDenialReason.LogOnlyEndpoint, "The selected endpoint is a UART log bridge, not a capture endpoint.");
        }

        if (string.IsNullOrWhiteSpace(selected.DeviceInstanceId))
        {
            return Denied(OpenDenialReason.IdentityUnavailable, "The selected endpoint exposes no device identity to match.");
        }

        IReadOnlyList<PnpPortInventoryEntry> entries;
        try
        {
            entries = inventory.ReadPresentPorts();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return Denied(OpenDenialReason.EndpointListUnavailable, "The list of present devices could not be read.");
        }

        DeviceRole required = OpenAuthorizer.RequiredRole(scope);
        bool usbObd = required == DeviceRole.UsbObdAdapter;
        ClosedPolicyEndpointDescriptor[] descriptors = [.. entries.Select(e => ToDescriptor(e, nextGeneration, usbObd))];
        ClosedPolicyEndpointDescriptor[] named = [.. descriptors.Where(d => string.Equals(d.CurrentPort, selected.CurrentPort, StringComparison.OrdinalIgnoreCase))];
        if (named.Length == 0)
        {
            return Denied(OpenDenialReason.EndpointNotFound, "The selected port is not currently present.");
        }

        if (named.Length > 1)
        {
            return Denied(OpenDenialReason.EndpointAmbiguous, "More than one endpoint claims the selected port.");
        }

        ClosedPolicyEndpointDescriptor current = named[0];
        if (current.Role == DeviceRole.UartLogBridge)
        {
            return Denied(OpenDenialReason.LogOnlyEndpoint, "The current endpoint on this port is a UART log bridge (e.g. CH343), not a capture endpoint.");
        }

        if (selected.Role != required || current.Role != required)
        {
            return Denied(OpenDenialReason.RoleMismatch, "The selected endpoint is not the kind of device this scope is for.");
        }

        if (!string.Equals(selected.DeviceInstanceId, current.DeviceInstanceId, StringComparison.OrdinalIgnoreCase))
        {
            return Denied(OpenDenialReason.ArrivalChanged, "The port now points to a different device instance than was selected.");
        }

        EndpointSnapshot[] snapshots = [.. entries.Select(e => ToSnapshot(e, usbObd))];
        OpenDecision decision = OpenAuthorizer.Evaluate(
            policy,
            scope,
            buildId,
            nowUtc,
            selected.CurrentPort,
            snapshots,
            requiredDuration);
        if (!decision.IsAllowed)
        {
            return new ClosedPolicyResolutionResult(false, decision, current);
        }

        var selectedSnapshot = new EndpointSnapshot(
            selected.CurrentPort,
            selected.DeviceInstanceId,
            selected.ArrivalStamp ?? string.Empty);
        if (!OpenAuthorizer.IsSameArrival(selectedSnapshot, decision.Endpoint!))
        {
            return Denied(OpenDenialReason.ArrivalChanged, "The device changed or re-arrived since it was selected; select the port again.");
        }

        return new ClosedPolicyResolutionResult(true, decision, current);
    }

    private static ClosedPolicyResolutionResult Denied(OpenDenialReason reason, string message) =>
        new(false, OpenDecision.Deny(reason, message), null);

    private static ClosedPolicyEndpointDescriptor ToDescriptor(PnpPortInventoryEntry device, long generation, bool usbObd)
    {
        EndpointSnapshot snapshot = ToSnapshot(device, usbObd);
        string iface = !string.IsNullOrWhiteSpace(device.Interface)
            ? device.Interface
            : ExtractInterfaceName(device.InstanceId);

        return new ClosedPolicyEndpointDescriptor(
            Role: RoleOf(device, usbObd),
            DeviceInstanceId: snapshot.DeviceIdentity,
            Interface: iface,
            CurrentPort: device.PortName,
            Generation: generation,
            ArrivalStamp: snapshot.ArrivalStamp,
            HardwareDescription: device.HardwareDescription);
    }

    private static EndpointSnapshot ToSnapshot(PnpPortInventoryEntry device, bool usbObd)
    {
        DeviceRole role = RoleOf(device, usbObd);
        // A Bluetooth port is identified by its whole instance id, which carries the remote device's address.
        string? identity = TryGetUsbSerialIdentity(device.InstanceId)
            ?? (BluetoothAdapters.TryGetRemoteAddress(device.InstanceId) is null ? null : device.InstanceId);
        if (identity is not null)
        {
            return new EndpointSnapshot(device.PortName, identity, Stamp(device.LastArrivalFileTime), role);
        }

        // Windows gives an FTDI cable's port its own FTDIBUS id; the USB serial number is on the parent device.
        if ((IsUsbInterface(device.InstanceId) || (usbObd && IsFtdiPort(device.InstanceId))) &&
            device.ParentInstanceId is not null &&
            TryGetUsbSerialIdentity(device.ParentInstanceId) is { } parentIdentity)
        {
            string stamp = device.LastArrivalFileTime is null || device.ParentLastArrivalFileTime is null
                ? string.Empty
                : $"{Stamp(device.LastArrivalFileTime)}/{Stamp(device.ParentLastArrivalFileTime)}";
            return new EndpointSnapshot(device.PortName, parentIdentity, stamp, role);
        }

        return new EndpointSnapshot(device.PortName, null, Stamp(device.LastArrivalFileTime), role);
    }

    private static string ExtractInterfaceName(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return "Unknown";
        }

        string[] parts = instanceId.Split('\\');
        if (parts.Length >= 2)
        {
            int miIndex = parts[1].IndexOf("&MI_", StringComparison.OrdinalIgnoreCase);
            if (miIndex >= 0)
            {
                return parts[1][(miIndex + 1)..];
            }

            return parts[0];
        }

        return "Ports";
    }

    private static string Stamp(long? fileTime) =>
        fileTime is > 0 ? fileTime.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

    private static bool IsUsbDeviceWithSerial(string instanceId)
    {
        string[] parts = instanceId.Split('\\');
        if (parts.Length != 3 || !string.Equals(parts[0], "USB", StringComparison.OrdinalIgnoreCase) || !DeviceHardwareId().IsMatch(parts[1]))
        {
            return false;
        }

        string serial = parts[2];
        return serial.Length is > 0 and <= 126 &&
            !serial.Contains('&', StringComparison.Ordinal) &&
            serial.All(c => !char.IsWhiteSpace(c) && !char.IsControl(c));
    }

    private static bool IsUsbInterface(string instanceId)
    {
        string[] parts = instanceId.Split('\\');
        return parts.Length == 3 &&
            string.Equals(parts[0], "USB", StringComparison.OrdinalIgnoreCase) &&
            InterfaceHardwareId().IsMatch(parts[1]) &&
            parts[2].Length > 0;
    }

    [GeneratedRegex("^VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceHardwareId();

    [GeneratedRegex("^VID_[0-9A-Fa-f]{4}&PID_[0-9A-Fa-f]{4}&MI_[0-9A-Fa-f]{2}$", RegexOptions.CultureInvariant)]
    private static partial Regex InterfaceHardwareId();
}
