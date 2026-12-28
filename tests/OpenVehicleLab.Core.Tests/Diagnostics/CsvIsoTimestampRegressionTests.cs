using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Regression for review finding R-001: ISO-8601 'T' timestamps without an offset must keep their date.</summary>
[TestFixture]
public sealed class CsvIsoTimestampRegressionTests
{
    // Expected values are hand-derived Unix epoch milliseconds (UTC wall-clock reading), independent of the parser:
    // 2024-05-01T00:00:00Z = 1714521600 s; +10 h = 1714557600 s.
    private const long Day1At1000 = 1_714_557_600_000L;
    private const long OneDayMs = 86_400_000L;

    [TestCase("2024-05-01T10:00:00", Day1At1000)]
    [TestCase("2024-05-02T10:00:00", Day1At1000 + OneDayMs)]
    [TestCase("2024-05-02T10:00:00.250", Day1At1000 + OneDayMs + 250)]
    [TestCase("2024-05-01 10:00:00", Day1At1000)]
    [TestCase("2024-05-01T10:00:00Z", Day1At1000)]
    [TestCase("2024-05-01T12:00:00+02:00", Day1At1000)]
    [TestCase("10:30:00", 37_800_000L)]
    [TestCase("10:30", 37_800_000L)]
    [TestCase("10:30:00.250", 37_800_250L)]
    public void TextKeepsItsDateOrGivesMillisecondsOfDay(string text, long expectedMs)
    {
        bool ok = CsvSignalMapper.TryParseTimestamp(text, CsvTimestampKind.DeviceOrWallClockUnspecifiedTimezone, '.', out long ticks);
        Assert.That(ok, Is.True);
        Assert.That(ticks, Is.EqualTo(expectedMs));
    }
}
