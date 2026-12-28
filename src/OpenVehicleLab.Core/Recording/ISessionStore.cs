using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public interface ISessionStore
{
    ValueTask<ISessionWriter> CreateSessionAsync(
        SessionInitRequest request,
        CancellationToken cancellationToken
    );
}
