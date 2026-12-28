using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

public enum CapabilityAvailability : byte
{
    Supported = 1,
    Unsupported = 2,
    Unknown = 3,
    NotApplicable = 4,
}
