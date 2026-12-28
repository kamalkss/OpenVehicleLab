using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

public enum AcquisitionMethod : byte
{
    Generator = 1,
    LiveAdapter = 2,
    FileImport = 3,
}
