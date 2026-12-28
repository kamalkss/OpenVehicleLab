using System.Buffers.Binary;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Interpretation;

public enum InterpretationEntryTag : byte
{
    DecodedRaw = 1,
    PassthroughSample = 2,
    QualityEventRef = 3,
    DecoderFailure = 4,
}
