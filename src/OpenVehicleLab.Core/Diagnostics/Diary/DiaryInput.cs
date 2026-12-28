using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>Reads what a person types. Null means that it was not understood, and nothing is guessed.</summary>
public static class DiaryInput
{
    /// <summary>Keeps a full diary within the size that the app can read again.</summary>
    public const int MaxTitle = 200;

    public const int MaxNotes = 1_000;

    private const decimal MaxMileage = 9_999_999;
    private const decimal MaxLitres = 1_000;
    private static readonly string[] DateFormats = ["yyyy-M-d", "d/M/yyyy", "d.M.yyyy", "d-M-yyyy", "d MMM yyyy", "d MMMM yyyy"];

    /// <summary>With numbers only, the day comes first. The year needs four digits.</summary>
    public static DateOnly? Date(string text) =>
        DateOnly.TryParseExact(text?.Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;

    /// <summary>A point, comma or space before exactly three digits is a thousands mark, because no counter shows thousandths.</summary>
    public static decimal? Mileage(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string typed = text.Trim();
        string[] groups = typed.Split(' ', ',', '.', '\u00A0', '\u202F');
        string part = groups.Length > 1 && groups[^1].Length is 1 or 2 && typed[^(groups[^1].Length + 1)] is ',' or '.'
            ? groups[^1] : string.Empty;
        string[] whole = part.Length > 0 ? groups[..^1] : groups;
        return whole.Length == 1 || (whole[0].Length <= 3 && whole.Skip(1).All(static g => g.Length == 3)) ? Number(whole, part, MaxMileage) : null;
    }

    /// <summary>A point or a comma is a decimal mark, as on a receipt.</summary>
    public static decimal? Litres(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] groups = text.Trim().Split(',', '.');
        return groups.Length <= 2 && Number(groups[..1], groups.Length == 2 ? groups[1] : string.Empty, MaxLitres) is > 0 and var litres ? litres : null;
    }

    private static decimal? Number(string[] whole, string part, decimal most)
    {
        if (whole.Any(static g => g.Length == 0) || !whole.Append(part).All(static g => g.All(char.IsAsciiDigit)))
        {
            return null;
        }

        string digits = string.Concat(whole);
        return decimal.TryParse(part.Length == 0 ? digits : $"{digits}.{part}", NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value) && value <= most
            ? value
            : null;
    }
}
