using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public enum ProvenanceVerification : byte
{
    Unverified = 0,
    SyntheticDeclared = 1,
    Verified = 2,
}
