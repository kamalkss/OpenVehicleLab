using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public enum EvidenceOrigin : byte
{
    Synthetic = 1,
    Physical = 2,
    Unknown = 3,
}
