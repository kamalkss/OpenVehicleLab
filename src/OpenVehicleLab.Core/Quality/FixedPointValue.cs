using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Quality;

/// <summary>
/// Signed decimal fixed-point value: Mantissa * 10^ScaleExponent.
/// Preserves original reported precision without silent normalization.
/// </summary>
public readonly record struct FixedPointValue
{
    public FixedPointValue(long mantissa, sbyte scaleExponent)
    {
        if (
            scaleExponent < EvidenceLimits.MinScaleExponent
            || scaleExponent > EvidenceLimits.MaxScaleExponent
        )
        {
            throw new ArgumentOutOfRangeException(
                nameof(scaleExponent),
                scaleExponent,
                $"Scale exponent must be in [{EvidenceLimits.MinScaleExponent}, {EvidenceLimits.MaxScaleExponent}]."
            );
        }

        Mantissa = mantissa;
        ScaleExponent = scaleExponent;
        IsInitialized = true;
    }

    public long Mantissa { get; }
    public sbyte ScaleExponent { get; }
    public bool IsInitialized { get; }

    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"{Mantissa}e{ScaleExponent}");
}
