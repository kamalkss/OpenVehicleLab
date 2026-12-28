using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Service 06 results in words (CAR-50). A unit is listed only where python-OBD's table and a second source (GM's
/// published Mode $06 table, or the unit appendix of SAE J1979) give the same size, unit and sign. Anything else keeps
/// its raw numbers. A dimensionless number has no unit. Monitor and test names are those of SAE J1979.
/// </summary>
public static class ObdSelfTestText
{
    private static readonly Dictionary<byte, (decimal Factor, decimal Offset, string Unit)> Units = new()
    {
        [0x01] = (1m, 0, ""),
        [0x02] = (0.1m, 0, ""),
        [0x03] = (0.01m, 0, ""),
        [0x04] = (0.001m, 0, ""),
        [0x05] = (0.0000305m, 0, ""),
        [0x06] = (0.000305m, 0, ""),
        [0x07] = (0.25m, 0, "rpm"),
        [0x08] = (0.01m, 0, "km/h"),
        [0x09] = (1m, 0, "km/h"),
        [0x0A] = (0.122m, 0, "mV"),
        [0x0B] = (0.001m, 0, "V"),
        [0x0C] = (0.01m, 0, "V"),
        [0x0D] = (0.00390625m, 0, "mA"),
        [0x0E] = (0.001m, 0, "A"),
        [0x0F] = (0.01m, 0, "A"),
        [0x10] = (1m, 0, "ms"),
        [0x11] = (100m, 0, "ms"),
        [0x12] = (1m, 0, "s"),
        [0x13] = (1m, 0, "mohm"),
        [0x14] = (1m, 0, "ohm"),
        [0x15] = (1m, 0, "kohm"),
        [0x16] = (0.1m, -40m, "degC"),
        [0x17] = (0.01m, 0, "kPa"),
        [0x18] = (0.0117m, 0, "kPa"),
        [0x19] = (0.079m, 0, "kPa"),
        [0x1A] = (1m, 0, "kPa"),
        [0x1B] = (10m, 0, "kPa"),
        [0x1C] = (0.01m, 0, "deg"),
        [0x1D] = (0.5m, 0, "deg"),
        [0x1E] = (0.0000305m, 0, "ratio"),
        [0x1F] = (0.05m, 0, "ratio"),
        [0x20] = (0.00390625m, 0, "ratio"),
        [0x21] = (1m, 0, "mHz"),
        [0x22] = (1m, 0, "Hz"),
        [0x23] = (1m, 0, "kHz"),
        [0x24] = (1m, 0, "count"),
        [0x25] = (1m, 0, "km"),
        [0x26] = (0.1m, 0, "mV/ms"),
        [0x27] = (0.01m, 0, "g/s"),
        [0x28] = (1m, 0, "g/s"),
        [0x29] = (0.25m, 0, "Pa/s"),
        [0x2A] = (0.001m, 0, "kg/h"),
        [0x2B] = (1m, 0, ""),
        [0x2C] = (0.01m, 0, "g/cyl"),
        [0x2D] = (0.01m, 0, "mg/stroke"),
        [0x2F] = (0.01m, 0, "%"),
        [0x30] = (0.001526m, 0, "%"),
        [0x31] = (0.001m, 0, "L"),
        [0x32] = (0.0000305m, 0, "inch"),
        [0x33] = (0.00024414m, 0, "ratio"),
        [0x34] = (1m, 0, "min"),
        [0x35] = (10m, 0, "ms"),
        [0x36] = (0.01m, 0, "g"),
        [0x37] = (0.1m, 0, "g"),
        [0x38] = (1m, 0, "g"),
        [0x39] = (0.01m, -327.68m, "%"),
        [0x3C] = (0.1m, 0, "us"),
        [0x3F] = (0.01m, 0, "L"),
        [0x41] = (0.01m, 0, "uA"),
        [0x81] = (1m, 0, ""),
        [0x83] = (0.01m, 0, ""),
        [0x84] = (0.001m, 0, ""),
        [0x85] = (0.0000305m, 0, ""),
        [0x86] = (0.000305m, 0, ""),
        [0x8A] = (0.122m, 0, "mV"),
        [0x8B] = (0.001m, 0, "V"),
        [0x8C] = (0.01m, 0, "V"),
        [0x8D] = (0.00390625m, 0, "mA"),
        [0x8E] = (0.001m, 0, "A"),
        [0x90] = (1m, 0, "ms"),
        [0x96] = (0.1m, 0, "degC"),
        [0x9C] = (0.01m, 0, "deg"),
        [0x9D] = (0.5m, 0, "deg"),
        [0xA8] = (1m, 0, "g/s"),
        [0xA9] = (0.25m, 0, "Pa/s"),
        [0xAF] = (0.01m, 0, "%"),
        [0xB0] = (0.003052m, 0, "%"),
        [0xB1] = (2m, 0, "mV/s"),
        [0xFC] = (0.01m, 0, "kPa"),
        [0xFD] = (0.001m, 0, "kPa"),
        [0xFE] = (0.25m, 0, "Pa"),
    };

    public static string Describe(ObdMonitorTestResult result)
    {
        if (HasNotRun(result))
        {
            return "no result: value and limits are all zero, so the test may not have run";
        }

        if (!Units.TryGetValue(result.UnitAndScalingId, out (decimal Factor, decimal Offset, string Unit) unit))
        {
            // Without the unit we do not know whether the numbers are signed, so both readings must agree.
            string verdict = IsInside(result) switch { null => "cannot tell if inside the limits", true => "inside", _ => "OUTSIDE" };
            return string.Create(CultureInfo.InvariantCulture,
                $"raw {result.RawTestValue} (limits {result.RawMinLimit} to {result.RawMaxLimit}, unit 0x{result.UnitAndScalingId:X2} not known): {verdict}");
        }

        // Unit numbers from 0x80 up are signed in both source tables.
        bool isSigned = result.UnitAndScalingId >= 0x80;
        decimal Scale(ushort raw) => ((isSigned ? (short)raw : (decimal)raw) * unit.Factor) + unit.Offset;
        string With(decimal number) => unit.Unit.Length == 0 ? Text(number) : $"{Text(number)} {unit.Unit}";

        decimal value = Scale(result.RawTestValue);
        decimal min = Scale(result.RawMinLimit);
        decimal max = Scale(result.RawMaxLimit);

        // A limit at the end of the scale cannot be crossed, so the distance to it means nothing.
        bool hasMin = result.RawMinLimit != (isSigned ? 0x8000 : 0);
        bool hasMax = result.RawMaxLimit != (isSigned ? 0x7FFF : 0xFFFF);
        string margin = value < min ? $"OUTSIDE, below the lowest by {With(min - value)}"
            : value > max ? $"OUTSIDE, above the highest by {With(value - max)}"
            : hasMin && hasMax ? $"inside, {With(Math.Min(value - min, max - value))} from the nearest limit"
            : hasMax ? $"inside, {With(max - value)} below the highest"
            : $"inside, {With(value - min)} above the lowest";
        if (!hasMin && !hasMax)
        {
            return $"{With(value)}: the car gives no limit";
        }

        string close = CloseShare(result) is { } share
            ? string.Create(CultureInfo.InvariantCulture, $"; close to the limit: {share * 100:0.#} % of it left")
            : string.Empty;
        return $"{With(value)} (limits {Text(min)} to {With(max)}): {margin}{close}";
    }

    /// <summary>
    /// What is left to the nearest limit, as a share of that limit, when it is inside and below 5 %. Null otherwise, and
    /// for a temperature or a limit of zero, where a share means nothing.
    /// </summary>
    private static decimal? CloseShare(ObdMonitorTestResult result) =>
        MarginShare(result) is { } share && share >= 0 && share < 0.05m ? share : null;

    /// <summary>
    /// What is left to the nearest limit, as a share of that limit, negative when outside. Null when the margin is not
    /// known, for a temperature and for a limit of zero.
    /// </summary>
    internal static decimal? MarginShare(ObdMonitorTestResult result)
    {
        if (MarginToLimit(result) is not { } margin || !Units.TryGetValue(result.UnitAndScalingId, out var unit) || unit.Unit == "degC")
        {
            return null;
        }

        bool isSigned = result.UnitAndScalingId >= 0x80;
        decimal Scale(ushort raw) => ((isSigned ? (short)raw : (decimal)raw) * unit.Factor) + unit.Offset;
        decimal value = Scale(result.RawTestValue);
        decimal? nearest = new (bool Has, decimal Limit)[]
        {
            (result.RawMinLimit != (isSigned ? 0x8000 : 0), Scale(result.RawMinLimit)),
            (result.RawMaxLimit != (isSigned ? 0x7FFF : 0xFFFF), Scale(result.RawMaxLimit)),
        }.Where(static l => l.Has).OrderBy(l => Math.Abs(value - l.Limit)).Select(static l => (decimal?)l.Limit).FirstOrDefault();
        return nearest is { } limit && limit != 0 ? margin / Math.Abs(limit) : null;
    }

    internal static bool IsClose(ObdMonitorTestResult result) => CloseShare(result) is not null;

    /// <summary>The monitor and test in words. A number the standard leaves to the maker says so.</summary>
    internal static string Name(ObdMonitorTestResult result)
    {
        if (MisfireName(result) is { } misfire)
        {
            return misfire;
        }

        byte id = result.MonitorId;
        static string Sensor(int index) => string.Create(CultureInfo.InvariantCulture, $"bank {(index / 4) + 1} sensor {(index % 4) + 1}");
        string monitor = id switch
        {
            >= 0x01 and <= 0x10 => $"Oxygen sensor monitor {Sensor(id - 0x01)}",
            >= 0x21 and <= 0x24 => $"Catalyst monitor bank {id - 0x20}",
            >= 0x31 and <= 0x34 => $"EGR monitor bank {id - 0x30}",
            >= 0x35 and <= 0x38 => $"VVT monitor bank {id - 0x34}",
            0x39 => "EVAP monitor (cap off or 0.150 inch)",
            0x3A => "EVAP monitor (0.090 inch)",
            0x3B => "EVAP monitor (0.040 inch)",
            0x3C => "EVAP monitor (0.020 inch)",
            0x3D => "EVAP purge flow monitor",
            >= 0x41 and <= 0x50 => $"Oxygen sensor heater monitor {Sensor(id - 0x41)}",
            >= 0x61 and <= 0x64 => $"Heated catalyst monitor bank {id - 0x60}",
            >= 0x71 and <= 0x74 => $"Secondary air monitor {id - 0x70}",
            >= 0x81 and <= 0x84 => $"Fuel system monitor bank {id - 0x80}",
            0x85 or 0x86 => $"Boost pressure control monitor bank {id - 0x84}",
            0x90 or 0x91 => $"NOx adsorber monitor bank {id - 0x8F}",
            0xA1 => "Misfire monitor, all cylinders",
            >= 0xA2 and <= 0xAD => $"Misfire monitor, cylinder {id - 0xA1}",
            _ => $"Self-test {id:X2}",
        };
        string test = result.TestId switch
        {
            0x01 => "rich-to-lean threshold voltage",
            0x02 => "lean-to-rich threshold voltage",
            0x03 => "low sensor voltage for switch time",
            0x04 => "high sensor voltage for switch time",
            0x05 => "rich-to-lean switch time",
            0x06 => "lean-to-rich switch time",
            0x07 => "minimum sensor voltage",
            0x08 => "maximum sensor voltage",
            0x09 => "time between sensor transitions",
            0x0A => "sensor period",
            >= 0x80 => $"test {result.TestId:X2} (manufacturer test)",
            _ => $"test {result.TestId:X2}",
        };
        return $"{monitor}: {test}";
    }

    /// <summary>The name of a misfire count, or null for any other test.</summary>
    internal static string? MisfireName(ObdMonitorTestResult result)
    {
        if (result is not { MonitorId: >= 0xA1 and <= 0xAD, TestId: 0x0B or 0x0C })
        {
            return null;
        }

        string where = result.MonitorId == 0xA1 ? "all cylinders" : $"cylinder {result.MonitorId - 0xA1}";
        return $"Misfires, {where} ({(result.TestId == 0x0B ? "10-drive average" : "this or last drive")})";
    }

    /// <summary>
    /// Both limits are the ends of the scale, so nothing can be outside them. Only known units are judged, because
    /// without one the ends of the scale are not known.
    /// </summary>
    internal static bool HasNoLimit(ObdMonitorTestResult result) =>
        !HasNotRun(result) && Units.ContainsKey(result.UnitAndScalingId)
        && result.RawMinLimit == (result.UnitAndScalingId >= 0x80 ? 0x8000 : 0)
        && result.RawMaxLimit == (result.UnitAndScalingId >= 0x80 ? 0x7FFF : 0xFFFF);

    /// <summary>Nothing but zeros is what a test that has not run may look like, so it is not a result (CAR-72).</summary>
    internal static bool HasNotRun(ObdMonitorTestResult result) => result is { RawTestValue: 0, RawMinLimit: 0, RawMaxLimit: 0 };

    /// <summary>Null when the unit is not known and the answer depends on whether the numbers are signed.</summary>
    internal static bool? IsInside(ObdMonitorTestResult result)
    {
        bool unsigned = Inside(result.RawTestValue, result.RawMinLimit, result.RawMaxLimit);
        bool signed = Inside((short)result.RawTestValue, (short)result.RawMinLimit, (short)result.RawMaxLimit);
        return Units.ContainsKey(result.UnitAndScalingId) ? (result.UnitAndScalingId >= 0x80 ? signed : unsigned)
            : signed == unsigned ? signed : null;
    }

    /// <summary>
    /// Distance to the nearest limit in the unit of the test, negative when outside. Null when the test has not run, the
    /// unit is not known, or both limits are the ends of the scale.
    /// </summary>
    internal static decimal? MarginToLimit(ObdMonitorTestResult result)
    {
        if (HasNotRun(result) || !Units.TryGetValue(result.UnitAndScalingId, out (decimal Factor, decimal Offset, string Unit) unit))
        {
            return null;
        }

        bool isSigned = result.UnitAndScalingId >= 0x80;
        decimal Number(ushort raw) => isSigned ? (short)raw : raw;
        decimal? above = result.RawMinLimit != (isSigned ? 0x8000 : 0) ? Number(result.RawTestValue) - Number(result.RawMinLimit) : null;
        decimal? below = result.RawMaxLimit != (isSigned ? 0x7FFF : 0xFFFF) ? Number(result.RawMaxLimit) - Number(result.RawTestValue) : null;
        return (above is null || below < above ? below : above) * unit.Factor;
    }

    private static bool Inside(int value, int min, int max) => value >= min && value <= max;

    private static string Text(decimal value) => value.ToString("0.#########", CultureInfo.InvariantCulture);
}
