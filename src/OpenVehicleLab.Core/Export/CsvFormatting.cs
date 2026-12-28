using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Export;

/// <summary>
/// Pure, culture-invariant CSV formatting, exact fixed-point decimal formatting (without Decimal/double overflow),
/// RFC-4180 quoting, and spreadsheet formula-injection neutralization for untrusted text fields.
/// </summary>
public static class CsvFormatting
{
    /// <summary>
    /// Formats a <see cref="FixedPointValue"/> across the entire Int64 mantissa and [-18, +18] scale range
    /// without floating-point rounding or System.Decimal overflow. Preserves declared fractional scale verbatim.
    /// </summary>
    public static string FormatFixedPoint(FixedPointValue value)
    {
        if (!value.IsInitialized)
        {
            throw new ArgumentException("FixedPointValue must be initialized.", nameof(value));
        }

        bool negative = value.Mantissa < 0;
        // Use ulong magnitude so long.MinValue does not overflow Math.Abs.
        ulong magnitude = negative
            ? unchecked((ulong)(-(value.Mantissa + 1)) + 1UL)
            : (ulong)value.Mantissa;
        string digits = magnitude.ToString(CultureInfo.InvariantCulture);
        int exp = value.ScaleExponent;
        string unsignedFormatted;
        if (exp == 0)
        {
            unsignedFormatted = digits;
        }
        else if (exp > 0)
        {
            unsignedFormatted = magnitude == 0 ? "0" : digits + new string('0', exp);
        }
        else
        {
            int fracDigits = -exp;
            if (digits.Length <= fracDigits)
            {
                unsignedFormatted = "0." + new string('0', fracDigits - digits.Length) + digits;
            }
            else
            {
                int split = digits.Length - fracDigits;
                unsignedFormatted = string.Concat(
                    digits.AsSpan(0, split),
                    ".",
                    digits.AsSpan(split)
                );
            }
        }

        return negative && magnitude != 0 ? "-" + unsignedFormatted : unsignedFormatted;
    }

    /// <summary>
    /// Neutralizes untrusted text fields against spreadsheet formula execution by prefixing an ASCII single quote (')
    /// when the field starts with (or begins after leading whitespace with) '=', '+', '-', '@', TAB, or CR.
    /// Do NOT apply this to trusted canonical numeric fields (e.g. negative numbers like '-5.0').
    /// </summary>
    public static string NeutralizeUntrustedText(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (NeedsFormulaNeutralization(value))
        {
            return "'" + value;
        }

        return value;
    }

    public static bool NeedsFormulaNeutralization(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        char first = value[0];
        if (IsFormulaTrigger(first))
        {
            return true;
        }

        // Also guard against leading whitespace/control bypasses (e.g. " =1+1").
        int idx = 0;
        while (
            idx < value.Length
            && (value[idx] == ' ' || value[idx] == '\t' || value[idx] == '\r' || value[idx] == '\n')
        )
        {
            idx++;
        }

        return idx < value.Length && IsFormulaTrigger(value[idx]);
    }

    /// <summary>
    /// Formats a CSV cell according to RFC-4180.
    /// </summary>
    public static string EscapeCsvCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        bool needsQuoting = false;
        foreach (char c in value)
        {
            if (c is ',' or '"' or '\r' or '\n')
            {
                needsQuoting = true;
                break;
            }
        }

        if (!needsQuoting)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        foreach (char c in value)
        {
            if (c == '"')
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(c);
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    public static string FormatUntrustedCell(string? value) =>
        EscapeCsvCell(NeutralizeUntrustedText(value));

    public static string FormatTrustedCell(string? value) => EscapeCsvCell(value);

    private static bool IsFormulaTrigger(char c) => c is '=' or '+' or '-' or '@' or '\t' or '\r';
}
