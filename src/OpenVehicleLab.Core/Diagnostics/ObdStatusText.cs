using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Standard items that are a list or a choice rather than one number (CAR-49). Each table is stated the same way by
/// Wikipedia "OBD-II PIDs" and OBDb/SAEJ1979. A reserved or unknown value, or a wrong length, is not described.
/// </summary>
public static class ObdStatusText
{
    private static readonly string[] Continuous = ["Misfire", "Fuel system", "Components"];

    private static readonly string?[] SparkTests =
    [
        "Catalyst", "Heated catalyst", "Evaporative system", "Secondary air", "A/C refrigerant or particulate filter",
        "Oxygen sensor", "Oxygen sensor heater", "EGR/VVT",
    ];

    private static readonly string?[] CompressionTests =
    [
        "NMHC catalyst", "NOx aftertreatment", null, "Boost pressure", null, "Exhaust gas sensor", "Particulate filter", "EGR/VVT",
    ];

    private static readonly string[] Standards =
    [
        "OBD-II (California)", "OBD (US federal)", "OBD and OBD-II", "OBD-I", "not OBD compliant", "EOBD", "EOBD and OBD-II",
        "EOBD and OBD", "EOBD, OBD and OBD-II", "JOBD", "JOBD and OBD-II", "JOBD and EOBD", "JOBD, EOBD and OBD-II",
    ];

    private static readonly string[] Fuels =
        ["not available", "petrol", "methanol", "ethanol", "diesel", "LPG", "CNG", "propane", "electric"];

    /// <summary>A plain name for an item shown in words, or null.</summary>
    public static string? Name(byte pid) => pid switch
    {
        0x12 => "Secondary Air Status",
        0x13 or 0x1D => "Oxygen Sensors Present",
        0x1C => "OBD Standard",
        0x1E => "Auxiliary Input",
        0x41 => "Readiness This Drive Cycle",
        0x4F => "Largest Values The Car Reports",
        0x50 => "Largest Air Flow The Car Reports",
        0x51 => "Fuel Type",
        _ => null,
    };

    /// <summary><paramref name="data"/> is the bytes after "41 xx".</summary>
    public static bool TryDescribe(byte pid, ReadOnlySpan<byte> data, out string? text)
    {
        text = pid switch
        {
            0x01 when data.Length == 4 =>
                $"Warning lamp {((data[0] & 0x80) != 0 ? "ON" : "off")}, {data[0] & 0x7F} codes. {Readiness(data)}",
            0x41 when data.Length == 4 => Readiness(data),
            0x12 when data.Length == 1 => data[0] switch
            {
                1 => "upstream of the catalytic converter",
                2 => "downstream of the catalytic converter",
                4 => "off or from outside air",
                8 => "pump on for diagnostics",
                _ => null,
            },
            0x13 when data.Length == 1 => Sensors(data[0], sensorsPerBank: 4),
            0x1D when data.Length == 1 => Sensors(data[0], sensorsPerBank: 2),
            0x1C when data.Length == 1 && data[0] >= 1 && data[0] <= Standards.Length => Standards[data[0] - 1],
            0x1E when data.Length == 1 => (data[0] & 0x01) != 0 ? "power take-off on" : "power take-off off",
            0x51 when data.Length == 1 && data[0] < Fuels.Length => Fuels[data[0]],
            0x4F when data.Length == 4 =>
                $"Largest values: lambda {Limit(data[0], 1, "")}, oxygen sensor {Limit(data[1], 1, " V")}, " +
                $"oxygen sensor current {Limit(data[2], 1, " mA")}, manifold pressure {Limit(data[3], 10, " kPa")}",
            0x50 when data.Length == 4 => $"Largest air flow {Limit(data[0], 10, " g/s")}",
            _ => null,
        };
        return text is not null;
    }

    private static string Readiness(ReadOnlySpan<byte> data)
    {
        (List<string> finished, List<string> unfinished) = ReadinessTests(data);
        static string Join(List<string> names) => names.Count == 0 ? "none" : string.Join(", ", names);
        return $"Finished: {Join(finished)}. Not finished: {Join(unfinished)}";
    }

    /// <summary>The car's own tests, from the four bytes of PID 01 or 41.</summary>
    internal static (List<string> Finished, List<string> Unfinished) ReadinessTests(ReadOnlySpan<byte> data)
    {
        var finished = new List<string>();
        var unfinished = new List<string>();
        for (int bit = 0; bit < Continuous.Length; bit++)
        {
            if ((data[1] & (1 << bit)) != 0)
            {
                ((data[1] & (0x10 << bit)) != 0 ? unfinished : finished).Add(Continuous[bit]);
            }
        }

        string?[] names = (data[1] & 0x08) != 0 ? CompressionTests : SparkTests;
        for (int bit = 0; bit < names.Length; bit++)
        {
            if ((data[2] & (1 << bit)) != 0 && names[bit] is { } name)
            {
                ((data[3] & (1 << bit)) != 0 ? unfinished : finished).Add(name);
            }
        }

        return (finished, unfinished);
    }

    private static string Sensors(byte bits, int sensorsPerBank)
    {
        var present = new List<string>();
        for (int bit = 0; bit < 8; bit++)
        {
            if ((bits & (1 << bit)) != 0)
            {
                present.Add($"bank {(bit / sensorsPerBank) + 1} sensor {(bit % sensorsPerBank) + 1}");
            }
        }

        return present.Count == 0 ? "none" : string.Join(", ", present);
    }

    private static string Limit(byte value, int factor, string unit) =>
        value == 0 ? "car default" : (value * factor).ToString(CultureInfo.InvariantCulture) + unit;
}
