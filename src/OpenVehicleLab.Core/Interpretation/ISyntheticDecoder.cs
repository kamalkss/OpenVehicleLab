using System.Buffers.Binary;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Interpretation;

/// <summary>
/// Pure, stateless, reviewed synthetic decoder for internal ovl.synthetic.raw.v1 evidence.
/// </summary>
public interface ISyntheticDecoder
{
    string ShortName { get; }

    string DecoderId { get; }

    string DecoderVersion { get; }

    string DefinitionId { get; }

    string DefinitionVersion { get; }

    InterpretedRecord Interpret(AssembledRecord record);
}
