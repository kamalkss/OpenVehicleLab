using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>One valid input with its time and evidence. An input without a value never becomes one of these.</summary>
internal sealed record DerivedInputReading(long Ticks, decimal Value, DiagnosticEvidenceReference Reference)
{
    /// <summary>Exact, or false when the number does not fit a decimal.</summary>
    public static bool TryToDecimal(FixedPointValue value, out decimal result)
    {
        result = value.Mantissa;
        try
        {
            for (int i = 0; i < value.ScaleExponent; i++)
            {
                result = checked(result * 10m);
            }
        }
        catch (OverflowException)
        {
            return false;
        }

        for (int i = 0; i > value.ScaleExponent; i--)
        {
            result /= 10m;
        }

        return true;
    }
}
