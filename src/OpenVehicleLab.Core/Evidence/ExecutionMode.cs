using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public enum ExecutionMode : byte
{
    Recording = 1,
    Replay = 2,
    Analysis = 3,
}
