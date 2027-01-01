using System.Collections.Immutable;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>An open gate G4 link: what every kind of reading through it can do.</summary>
internal interface IEnhancedLink : IAsyncDisposable
{
    /// <summary>The voltage at the car's socket as the adapter measures it, or null when it cannot.</summary>
    Task<double?> ReadBatteryVoltageAsync(CancellationToken cancellationToken);

    /// <summary>One of the few standard OBD reads the guard allows beside the module's own requests.</summary>
    Task<EnhancedReadOutcome> ReadStandardAsync(EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken);
}
