using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

public enum SampleValidity : byte
{
    Valid = 1,
    Missing = 2,
    Invalid = 3,
    Error = 4,
    Timeout = 5,
}
