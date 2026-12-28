using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// Pure decision logic that turns the present-device list into endpoint snapshots. Delegates to the shared
/// <see cref="ClosedPolicyEndpointSelector"/> in <c>OpenVehicleLab.Adapters.Wire</c> so CLI and Desktop
/// share one identity and arrival-mapping implementation.
/// </summary>
internal static class PresentEndpointMapper
{
    public static IReadOnlyList<EndpointSnapshot> Map(IEnumerable<PresentPortDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return ClosedPolicyEndpointSelector.MapSnapshots(
            devices.Select(d => new PnpPortInventoryEntry(
                d.PortName,
                d.InstanceId,
                d.LastArrivalFileTime,
                d.ParentInstanceId,
                d.ParentLastArrivalFileTime)));
    }

    /// <summary>The instance id when it is <c>USB\VID_xxxx&amp;PID_xxxx\&lt;serial&gt;</c> with a real serial; otherwise null.</summary>
    public static string? TryGetUsbSerialIdentity(string instanceId) =>
        ClosedPolicyEndpointSelector.TryGetUsbSerialIdentity(instanceId);
}
