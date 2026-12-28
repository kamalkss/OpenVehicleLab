using System.Globalization;

namespace OpenVehicleLab.Core.Export;

/// <summary>Every analysed reading of one recording as a table for a spreadsheet.</summary>
public static class ReadingsCsvWriter
{
    public static void Write(SessionReport session, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(output);
        output.Write("time_s,clock_segment,kind,sensor,module,value,unit,state\r\n");
        foreach (ReportReading reading in ReportReading.From(session.Report))
        {
            string[] cells =
            [
                reading.Seconds?.ToString("0.000", CultureInfo.InvariantCulture) ?? string.Empty,
                reading.ClockSegment?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                reading.IsFreezeFrame ? "freeze frame" : "live",
                CsvFormatting.FormatUntrustedCell(reading.Sensor),
                reading.Module,
                // A number is ours; words could hold anything.
                reading.Number is null ? CsvFormatting.FormatUntrustedCell(reading.Text) : reading.Text,
                CsvFormatting.FormatUntrustedCell(reading.Unit),
                reading.State,
            ];
            output.Write(string.Join(',', cells));
            output.Write("\r\n");
        }
    }
}
