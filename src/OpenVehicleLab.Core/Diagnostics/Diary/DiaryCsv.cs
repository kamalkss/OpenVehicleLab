using System.Globalization;
using OpenVehicleLab.Core.Export;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>The diary as a table for a spreadsheet, without folders and session IDs.</summary>
public static class DiaryCsv
{
    public static void Write(CarDiary diary, TextWriter writer)
    {
        ArgumentNullException.ThrowIfNull(diary);
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteLine("Date,Type,Title,Notes,Fault codes,Mileage,Mileage unit,Litres,Full tank,L/100 km,mpg (UK)");
        foreach (DiaryItem item in diary.Items)
        {
            VehicleHistoryEntry? entry = item.Entry;
            writer.WriteLine(string.Join(',', new[]
            {
                item.Day is { } day ? CarDiary.ForStorage(day) : item.When,
                item.Label,
                item.Title,
                item.Notes,
                string.Join(' ', item.Codes),
                Number(entry?.Odometer?.Value, "0.##"),
                entry?.Odometer is { } odometer ? odometer.InMiles ? "miles" : "km" : string.Empty,
                Number(entry?.Fuel?.Litres, "0.###"),
                entry?.Fuel is { } fuel ? fuel.IsFull ? "yes" : "no" : string.Empty,
                Number(item.FuelUse?.LitresPer100Km, "0.00"),
                Number(item.FuelUse?.MilesPerGallon, "0.00"),
            }.Select(CsvFormatting.FormatUntrustedCell)));
        }
    }

    private static string Number(decimal? value, string format) => value?.ToString(format, CultureInfo.InvariantCulture) ?? string.Empty;
}
