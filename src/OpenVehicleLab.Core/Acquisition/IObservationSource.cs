using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Single-use asynchronous observation source. Must be enumerated at most once.
/// </summary>
public interface IObservationSource : IAsyncDisposable
{
    SourceDescriptor Descriptor { get; }

    IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default);
}
