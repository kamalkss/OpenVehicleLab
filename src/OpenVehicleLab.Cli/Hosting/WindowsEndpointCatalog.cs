using System.Runtime.Versioning;
using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// Read-only Windows endpoint listing from Plug and Play, present devices only. Every endpoint is a COM port that is
/// plugged in right now; identity comes from a real USB serial number and the arrival stamp from the device's
/// last-arrival time (see <see cref="PresentEndpointMapper"/>). Nothing is opened, and the registry's historical
/// USB entries (which include unplugged devices) are not consulted.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsEndpointCatalog : IEndpointCatalog
{
    public IReadOnlyList<EndpointSnapshot> Snapshot() => PresentEndpointMapper.Map(SetupApiPortReader.ReadPresentPorts());
}
