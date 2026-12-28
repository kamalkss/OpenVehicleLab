using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public sealed record SessionRecoveryOutcome(
    string SessionId,
    SessionRecoveryStatus Status,
    long CommittedCursor,
    string Detail
);
