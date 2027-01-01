using System.Collections.Immutable;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>An open link that reads the verified signals of one definition pack.</summary>
internal interface ISensorReader : IEnhancedLink
{
    Task<EnhancedReadOutcome> ReadSignalAsync(EnhancedTarget target, ImmutableArray<byte> request, CancellationToken cancellationToken);
}
