using OpenVehicleLab.Adapters.Wire;
using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>An open link that can read one module's fault codes and their saved records, and nothing else.</summary>
internal interface IModuleFaultReader : IEnhancedLink
{
    /// <exception cref="InvalidOperationException">This module may not be asked. Nothing was sent.</exception>
    /// <exception cref="IOException">The link was lost. It is not opened again.</exception>
    Task<ImmutableArray<EnhancedReadOutcome>> ReadAsync(EnhancedTarget target, CancellationToken cancellationToken);
}
