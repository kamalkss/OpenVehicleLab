using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public enum EvidenceRepresentation : byte
{
    RawBytes = 1,
    ReportedSample = 2,
}
