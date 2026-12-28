using System.Globalization;

namespace OpenVehicleLab.Desktop.Bench;

/// <summary>
/// Decodes the invented frame layout of the bench generator firmware. It describes no real vehicle and must not be
/// applied to anything but that generator.
/// </summary>
internal sealed class BenchReadings
{
    public int? Rpm { get; private set; }
    public int? ThrottlePercent { get; private set; }
    public double? SpeedKmh { get; private set; }
    public int? Gear { get; private set; }
    public int? CoolantC { get; private set; }

    public void Apply(string id, string hexBytes)
    {
        byte[] data = Parse(hexBytes);
        if (id == "0x100" && data.Length >= 5)
        {
            Rpm = ((data[2] << 8) | data[3]) / 4;
            ThrottlePercent = data[4];
        }
        else if (id == "0x200" && data.Length >= 3)
        {
            SpeedKmh = ((data[0] << 8) | data[1]) / 100.0;
            Gear = data[2];
        }
        else if (id == "0x300" && data.Length >= 1)
        {
            CoolantC = data[0] - 40;
        }
    }

    private static byte[] Parse(string hex)
    {
        string digits = new([.. hex.Where(char.IsAsciiHexDigit)]);
        return digits.Length % 2 != 0
            ? []
            : Convert.FromHexString(digits);
    }

    public static string Format(double? value, string unit) =>
        value is { } v ? string.Create(CultureInfo.InvariantCulture, $"{v:0} {unit}") : "--";
}
