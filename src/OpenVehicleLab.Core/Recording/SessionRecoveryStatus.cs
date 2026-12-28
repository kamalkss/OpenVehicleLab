using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public enum SessionRecoveryStatus : byte
{
    AlreadyFinalized = 1,
    RecoveredAsCrashed = 2,
    ActiveWriterDetected = 3,
    CorruptOrUnsupported = 4,
}
