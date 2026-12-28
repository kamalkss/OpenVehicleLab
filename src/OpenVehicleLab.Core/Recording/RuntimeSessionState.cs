using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public enum RuntimeSessionState : byte
{
    Created = 1,
    Recording = 2,
    Draining = 3,
    Finalized = 4,
    Faulted = 5,
}
