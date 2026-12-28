using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

public enum OperationalOutcome : byte
{
    StoppedNormally = 1,
    Cancelled = 2,
    Faulted = 3,
    Interrupted = 4,
    Crashed = 5,
}
