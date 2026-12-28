using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

public enum Freshness : byte
{
    Fresh = 1,
    Stale = 2,
    Indeterminate = 3,
}
