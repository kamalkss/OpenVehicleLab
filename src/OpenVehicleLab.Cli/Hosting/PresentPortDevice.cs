namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// One Ports-class device that Windows reports as currently present, as read from Plug and Play without opening the port.
/// Arrival values are Windows FILETIME ticks of the device's last-arrival property, or null when Windows reported none.
/// </summary>
internal sealed record PresentPortDevice(
    string PortName,
    string InstanceId,
    long? LastArrivalFileTime,
    string? ParentInstanceId,
    long? ParentLastArrivalFileTime);
