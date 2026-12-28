using System.Buffers.Binary;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Interpretation;

/// <summary>
/// Explicit reviewed registry of supported synthetic decoders (no reflection or dynamic plugin loading).
/// </summary>
public static class SyntheticDecoderRegistry
{
    public static ISyntheticDecoder V1 { get; } =
        new SyntheticRawDecoder(
            alias: "v1",
            decoderVersion: "1.0.0",
            definitionVersion: "1.0",
            engineSpeedMultiplier: 5L,
            engineSpeedScaleExponent: -1
        ); // raw / 2  =>  (raw * 5) * 10^-1
    public static ISyntheticDecoder V2 { get; } =
        new SyntheticRawDecoder(
            alias: "v2",
            decoderVersion: "2.0.0",
            definitionVersion: "2.0",
            engineSpeedMultiplier: 25L,
            engineSpeedScaleExponent: -2
        ); // raw / 4  =>  (raw * 25) * 10^-2
    public static IReadOnlyList<string> KnownAliases { get; } = ["v1", "v2"];

    public static bool TryResolve(string? name, out ISyntheticDecoder? decoder)
    {
        decoder = name switch
        {
            "v1" or "1.0.0" => V1,
            "v2" or "2.0.0" => V2,
            _ => null,
        };
        return decoder is not null;
    }

    public static ISyntheticDecoder Resolve(string name)
    {
        if (!TryResolve(name, out ISyntheticDecoder? decoder) || decoder is null)
        {
            throw new ArgumentException(
                $"Unknown synthetic decoder '{name}'. Supported decoders: {string.Join(", ", KnownAliases)}.",
                nameof(name)
            );
        }

        return decoder;
    }
}
