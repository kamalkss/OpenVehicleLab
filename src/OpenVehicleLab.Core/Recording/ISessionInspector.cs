using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public interface ISessionInspector
{
    ValueTask<SessionInspectionSnapshot> InspectAsync(
        string sessionId,
        CancellationToken cancellationToken = default
    );
    ValueTask<AssembledEvidenceSession> ReadCommittedSessionAsync(
        string sessionId,
        CancellationToken cancellationToken = default
    );
}
