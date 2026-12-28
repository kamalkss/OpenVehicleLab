using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Conservative CSV signal/unit mapper and exact fixed-point decimal/timestamp parser.
/// Refuses unsafe conflations (gauge boost vs absolute MAP, fuel rail vs low-pressure fuel,
/// battery voltage vs ECM supply voltage, narrowband O2 vs wideband equivalence ratio).
/// </summary>
public static class CsvSignalMapper
{
    public static string ComputeFileSha256Hex(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var info = new FileInfo(filePath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("CSV import file not found.", filePath);
        }

        if (info.Length > CsvImportLimits.MaxFileBytes)
        {
            throw new InvalidDataException($"CSV file size ({info.Length} bytes) exceeds maximum import limit ({CsvImportLimits.MaxFileBytes} bytes).");
        }

        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static List<string> DeduplicateHeaders(IReadOnlyList<string> rawHeaders)
    {
        ArgumentNullException.ThrowIfNull(rawHeaders);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>(rawHeaders.Count);
        foreach (string raw in rawHeaders)
        {
            string baseHeader = string.IsNullOrWhiteSpace(raw) ? "UnnamedColumn" : raw.Trim();
            if (!counts.TryGetValue(baseHeader, out int seen))
            {
                counts[baseHeader] = 1;
                result.Add(baseHeader);
            }
            else
            {
                seen++;
                counts[baseHeader] = seen;
                result.Add(string.Create(CultureInfo.InvariantCulture, $"{baseHeader} (#{seen})"));
            }
        }

        return result;
    }

    public static void ExtractHeaderAndUnit(string header, out string baseName, out string rawUnit)
    {
        string trimmed = string.IsNullOrWhiteSpace(header) ? string.Empty : header.Trim();
        rawUnit = string.Empty;
        baseName = trimmed;

        if (trimmed.EndsWith(')'))
        {
            int open = trimmed.LastIndexOf('(');
            if (open > 0)
            {
                string candidateUnit = trimmed[(open + 1)..^1].Trim();
                if (candidateUnit.Length > 0 && candidateUnit.Length <= 24)
                {
                    baseName = trimmed[..open].Trim();
                    rawUnit = candidateUnit;
                    return;
                }
            }
        }

        if (trimmed.EndsWith(']'))
        {
            int open = trimmed.LastIndexOf('[');
            if (open > 0)
            {
                string candidateUnit = trimmed[(open + 1)..^1].Trim();
                if (candidateUnit.Length > 0 && candidateUnit.Length <= 24)
                {
                    baseName = trimmed[..open].Trim();
                    rawUnit = candidateUnit;
                }
            }
        }
    }

    public static string NormalizeUnit(string? rawUnit)
    {
        if (string.IsNullOrWhiteSpace(rawUnit))
        {
            return "unitless";
        }

        string u = rawUnit.Trim();
        if (u is "°C" or "℃" or "C" or "deg C" or "degC" or "Celsius")
        {
            return "degC";
        }

        if (u is "°F" or "℉" or "F" or "deg F" or "degF" or "Fahrenheit")
        {
            return "degF";
        }

        if (u is "%" or "pct" or "percent")
        {
            return "pct";
        }

        if (u.Equals("g/sec", StringComparison.OrdinalIgnoreCase) || u.Equals("g/s", StringComparison.OrdinalIgnoreCase))
        {
            return "g/s";
        }

        if (u.Equals("km/h", StringComparison.OrdinalIgnoreCase) || u.Equals("kmh", StringComparison.OrdinalIgnoreCase))
        {
            return "km/h";
        }

        if (u.Equals("rpm", StringComparison.OrdinalIgnoreCase))
        {
            return "rpm";
        }

        if (u.Equals("kpa", StringComparison.OrdinalIgnoreCase))
        {
            return "kPa";
        }

        if (u.Equals("psi", StringComparison.OrdinalIgnoreCase))
        {
            return "psi";
        }

        if (u.Equals("v", StringComparison.OrdinalIgnoreCase) || u.Equals("volts", StringComparison.OrdinalIgnoreCase))
        {
            return "V";
        }

        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or ':' or '/' or '-')
            {
                sb.Append(ch);
            }
            else if (ch == '%')
            {
                sb.Append("pct");
            }
            else if (char.IsWhiteSpace(ch))
            {
                sb.Append('_');
            }
        }

        string clean = sb.ToString().Trim('_');
        if (clean.Length == 0)
        {
            return "unitless";
        }

        return clean.Length > EvidenceLimits.MaxIdentifierBytes ? clean[..EvidenceLimits.MaxIdentifierBytes] : clean;
    }

    public static (string SignalId, string Note) SuggestMapping(string headerOrPidName, string? rawUnit)
    {
        ExtractHeaderAndUnit(headerOrPidName, out string baseName, out string extractedUnit);
        string unit = string.IsNullOrWhiteSpace(rawUnit) ? extractedUnit : rawUnit.Trim();
        string norm = NormalizeMatchKey(baseName);

        if (ContainsAny(norm, "gps"))
        {
            return (BuildImportedSignalId(baseName), "GPS/phone channel kept separate as imported signal.");
        }

        if (norm is "rpm" or "engine rpm" or "engine speed" or "enginespeed")
        {
            return ("obd.engine_speed", "Mapped to standardized SAE J1979 Engine Speed (review units: rpm expected).");
        }

        if (norm is "coolant temp" or "engine coolant temp" or "engine coolant temperature" or "ect" or "coolant temperature")
        {
            return ("obd.coolant_temp", "Mapped to Engine Coolant Temperature (unit preserved as recorded).");
        }

        if (norm is "intake air temp" or "intake air temperature" or "iat" or "air intake temp")
        {
            return ("obd.intake_air_temp", "Mapped to Intake Air Temperature.");
        }

        if (norm is "vehicle speed" or "vss" or "speed obd" or "obd speed")
        {
            return ("obd.vehicle_speed", "Mapped to Vehicle Speed (OBD).");
        }

        if (norm is "calculated load" or "calculated engine load" or "engine load" or "absolute load")
        {
            return ("obd.calculated_engine_load", "Mapped to Calculated Engine Load.");
        }

        if (ContainsAny(norm, "boost"))
        {
            return (BuildImportedSignalId(baseName), "Gauge boost kept separate from absolute MAP (obd.intake_manifold_abs_pressure).");
        }

        if (norm is "map" or "intake manifold pressure" or "intake manifold absolute pressure" or "manifold pressure")
        {
            return ("obd.intake_manifold_abs_pressure", "Mapped to Intake Manifold Absolute Pressure.");
        }

        if (norm is "maf" or "mass air flow" or "mass airflow" or "maf air flow" or "maf air flow rate")
        {
            return ("obd.maf_air_flow", "Mapped to Mass Air Flow.");
        }

        if (norm is "stft1" or "short term fuel trim bank 1" or "short term fuel trim 1" or "fuel trim bank 1 short term")
        {
            return ("obd.short_term_fuel_trim_bank1", "Mapped to STFT Bank 1.");
        }

        if (norm is "ltft1" or "long term fuel trim bank 1" or "long term fuel trim 1" or "fuel trim bank 1 long term")
        {
            return ("obd.long_term_fuel_trim_bank1", "Mapped to LTFT Bank 1.");
        }

        if (norm is "stft2" or "short term fuel trim bank 2" or "short term fuel trim 2" or "fuel trim bank 2 short term")
        {
            return ("obd.short_term_fuel_trim_bank2", "Mapped to STFT Bank 2.");
        }

        if (norm is "ltft2" or "long term fuel trim bank 2" or "long term fuel trim 2" or "fuel trim bank 2 long term")
        {
            return ("obd.long_term_fuel_trim_bank2", "Mapped to LTFT Bank 2.");
        }

        if (norm is "throttle position" or "tps" or "absolute throttle position")
        {
            return ("obd.throttle_position", "Mapped to Throttle Position (absolute).");
        }

        if (norm is "relative throttle position")
        {
            return ("obd.relative_throttle_position", "Mapped to Relative Throttle Position.");
        }

        if (norm is "commanded throttle actuator" or "commanded throttle")
        {
            return ("obd.commanded_throttle_actuator", "Mapped to Commanded Throttle Actuator.");
        }

        if (norm is "fuel rail pressure relative" or "fuel rail pressure relative to manifold vacuum")
        {
            return ("obd.fuel_rail_pressure_relative", "Mapped to Fuel Rail Pressure (relative to manifold vacuum).");
        }

        if (norm is "fuel rail pressure" or "fuel rail gauge pressure" or "frp")
        {
            return ("obd.fuel_rail_gauge_pressure", "Mapped to Fuel Rail Gauge Pressure (high-pressure/DI rail, distinct from low-pressure fuel).");
        }

        if (norm is "fuel pressure" or "fuel gauge pressure")
        {
            return ("obd.fuel_pressure", "Mapped to Fuel Pressure (gauge).");
        }

        if (norm is "engine oil temp" or "engine oil temperature" or "oil temp" or "oil temperature")
        {
            return ("obd.engine_oil_temp", "Mapped to Engine Oil Temperature.");
        }

        if (norm is "control module voltage" or "ecm voltage" or "ecu voltage" or "control module supply voltage")
        {
            return ("obd.control_module_voltage", "Mapped to Control Module Supply Voltage (distinct from adapter/battery terminal readings).");
        }

        if (norm is "battery voltage" or "voltage" or "obd adapter voltage" or "adapter voltage")
        {
            return (BuildImportedSignalId(baseName), "Kept as imported voltage (may reflect adapter/battery terminal rather than ECU PID 0x42).");
        }

        if (norm is "commanded air fuel equivalence ratio" or "equivalence ratio" or "commanded lambda" or "lambda")
        {
            return ("obd.commanded_air_fuel_equiv_ratio", "Mapped to Commanded Air/Fuel Equivalence Ratio (lambda).");
        }

        if (ContainsAny(norm, "o2", "oxygen") && ContainsAny(norm, "volt"))
        {
            return (BuildImportedSignalId(baseName), "Narrowband O2 voltage kept distinct from wideband AFR equivalence ratio.");
        }

        if (norm is "timing advance" or "ignition timing" or "spark advance")
        {
            return ("obd.timing_advance", "Mapped to Ignition Timing Advance.");
        }

        if (norm is "barometric pressure" or "baro")
        {
            return ("obd.barometric_pressure", "Mapped to Barometric Pressure.");
        }

        if (norm is "ambient air temp" or "ambient air temperature" or "ambient temp")
        {
            return ("obd.ambient_air_temp", "Mapped to Ambient Air Temperature.");
        }

        string note = string.IsNullOrWhiteSpace(unit)
            ? "Unmapped signal (no PID or ECU assumed)."
            : $"Unmapped signal (unit '{unit}' preserved; no PID or ECU assumed).";
        return (BuildImportedSignalId(baseName), note);
    }

    public static string BuildImportedSignalId(string header)
    {
        var sb = new StringBuilder("imported.");
        bool prevUnderscore = false;
        foreach (char ch in header.Trim())
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevUnderscore = false;
            }
            else if (!prevUnderscore && sb.Length > "imported.".Length)
            {
                sb.Append('_');
                prevUnderscore = true;
            }

            if (sb.Length >= 96)
            {
                break;
            }
        }

        string id = sb.ToString().TrimEnd('_');
        return id.Length <= "imported.".Length ? "imported.unknown_signal" : id;
    }

    public static bool TryParseDecimalFixedPoint(
        string? raw,
        char decimalSeparator,
        out FixedPointValue? value,
        out bool isMissing)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            isMissing = true;
            return false;
        }

        string s = raw.Trim();
        if (s is "-" or "--" or "---"
            || s.Equals("N/A", StringComparison.OrdinalIgnoreCase)
            || s.Equals("NA", StringComparison.OrdinalIgnoreCase)
            || s.Equals("null", StringComparison.OrdinalIgnoreCase)
            || s.Equals("NaN", StringComparison.OrdinalIgnoreCase)
            || s.Equals("Infinity", StringComparison.OrdinalIgnoreCase)
            || s.Equals("-Infinity", StringComparison.OrdinalIgnoreCase))
        {
            isMissing = true;
            return false;
        }

        isMissing = false;
        if (decimalSeparator == ',')
        {
            // Reject mixed '.' when ',' is the declared decimal separator unless there's no ambiguity.
            if (s.Contains('.', StringComparison.Ordinal))
            {
                return false;
            }

            s = s.Replace(',', '.');
        }
        else if (s.Contains(',', StringComparison.Ordinal))
        {
            return false;
        }

        if (!decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        bool negative = s.StartsWith('-');
        if (s.StartsWith('+') || s.StartsWith('-'))
        {
            s = s[1..];
        }

        int dotIndex = s.IndexOf('.');
        string digits;
        sbyte scaleExponent;
        if (dotIndex < 0)
        {
            digits = s;
            scaleExponent = 0;
        }
        else
        {
            int fracDigits = s.Length - dotIndex - 1;
            if (fracDigits > 12)
            {
                digits = string.Concat(s.AsSpan(0, dotIndex), s.AsSpan(dotIndex + 1, 12));
                scaleExponent = -12;
            }
            else
            {
                digits = s[..dotIndex] + s[(dotIndex + 1)..];
                scaleExponent = (sbyte)(-fracDigits);
            }
        }

        if (!long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out long mantissa))
        {
            return false;
        }

        if (negative)
        {
            mantissa = -mantissa;
        }

        value = new FixedPointValue(mantissa, scaleExponent);
        return true;
    }

    public static bool TryParseTimestamp(
        string? raw,
        CsvTimestampKind kind,
        char decimalSeparator,
        out long ticks)
    {
        ticks = 0;
        if (kind == CsvTimestampKind.MissingTime)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string s = raw.Trim();
        if (kind == CsvTimestampKind.RelativeSeconds)
        {
            if (decimalSeparator == ',')
            {
                if (s.Contains('.', StringComparison.Ordinal))
                {
                    return false;
                }

                s = s.Replace(',', '.');
            }

            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds)
                && double.IsFinite(seconds))
            {
                // Reject values that do not fit a long tick count instead of letting the cast saturate/wrap.
                double scaled = Math.Round(seconds * 1_000_000.0);
                if (scaled < long.MinValue || scaled >= 9_223_372_036_854_775_808.0)
                {
                    return false;
                }

                ticks = (long)scaled;
                return true;
            }

            if (TimeSpan.TryParse(s, CultureInfo.InvariantCulture, out TimeSpan elapsed))
            {
                ticks = (long)Math.Round(elapsed.TotalSeconds * 1_000_000.0);
                return true;
            }

            return false;
        }

        string[] commonFormats =
        [
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss",
            "dd-MMM-yyyy HH:mm:ss.fff",
            "dd-MMM-yyyy HH:mm:ss",
            "MM/dd/yyyy HH:mm:ss.fff",
            "dd/MM/yyyy HH:mm:ss.fff",
        ];

        if (DateTime.TryParseExact(s, commonFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime exactDt))
        {
            ticks = new DateTimeOffset(DateTime.SpecifyKind(exactDt, DateTimeKind.Unspecified), TimeSpan.Zero).ToUnixTimeMilliseconds();
            return true;
        }

        // Time of day without a date: the parser would otherwise anchor it to the date the import runs on (an
        // invented, run-dependent date). Use a fixed reference day so the value is the time of day in milliseconds.
        // Strict exact formats only: the lenient TimeOnly.TryParse also accepts an ISO "yyyy-MM-ddTHH:mm:ss" string and
        // silently discards its date (review finding R-001).
        string[] timeOnlyFormats =
        [
            "H:mm", "H:mm:ss", "H:mm:ss.FFFFFFF",
            "h:mm tt", "h:mm:ss tt", "h:mm:ss.FFFFFFF tt",
        ];
        if (TimeOnly.TryParseExact(s, timeOnlyFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out TimeOnly timeOfDay))
        {
            ticks = timeOfDay.Ticks / TimeSpan.TicksPerMillisecond;
            return true;
        }

        // Offset-bearing text is converted to UTC deterministically (never to the machine's local zone); text without
        // an offset keeps its wall-clock reading.
        if (DateTimeOffset.TryParse(
            s,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces,
            out DateTimeOffset parsedDto))
        {
            ticks = parsedDto.ToUnixTimeMilliseconds();
            return true;
        }

        return false;
    }

    private static string NormalizeMatchKey(string header)
    {
        var sb = new StringBuilder();
        bool prevSpace = true;
        foreach (char ch in header)
        {
            if (char.IsAsciiLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                prevSpace = false;
            }
            else if (!prevSpace)
            {
                sb.Append(' ');
                prevSpace = true;
            }
        }

        return sb.ToString().Trim();
    }

    private static bool ContainsAny(string text, params string[] terms) =>
        terms.Any(t => text.Contains(t, StringComparison.Ordinal));
}
