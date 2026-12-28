using OpenVehicleLab.Core.Authorization;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>Lists serial endpoints without opening any of them. Implementations must never probe by opening.</summary>
internal interface IEndpointCatalog
{
    IReadOnlyList<EndpointSnapshot> Snapshot();
}
