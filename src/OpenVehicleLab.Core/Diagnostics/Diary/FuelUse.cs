using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>
/// Fuel use from fill-ups. It is only known from one full tank to the next, because only then the fuel that was filled is the
/// fuel that was used. It needs no sensor of the car.
/// </summary>
public sealed class FuelUse
{
    private const string Missed = "A fill-up before this one is not in the diary.";
    private readonly Dictionary<string, FuelResult> _results = new(StringComparer.Ordinal);
    private readonly FuelResult? _all;
    private readonly int _count;

    private FuelUse(IEnumerable<VehicleHistoryEntry> entries)
    {
        bool started = false;
        bool inMiles = false;
        decimal lastFull = 0;
        decimal highest = 0;
        decimal litres = 0;
        decimal allKilometres = 0;
        decimal allLitres = 0;
        string? broken = null;
        VehicleHistoryEntry[] fillUps = [.. entries.Where(static e => e.Fuel is not null)];
        foreach (VehicleHistoryEntry entry in fillUps.Where(static e => CarDiary.DayOf(e) is null))
        {
            _results[entry.EntryId] = No("There is no date.");
        }

        foreach (VehicleHistoryEntry entry in fillUps.Where(static e => CarDiary.DayOf(e) is not null)
            .OrderBy(static e => CarDiary.DayOf(e)).ThenBy(static e => e.Odometer?.Kilometres ?? decimal.MaxValue).ThenBy(static e => e.CreatedUtc, StringComparer.Ordinal))
        {
            FuelFillUp fuel = entry.Fuel!;
            litres += fuel.Litres;
            if (fuel.MissedBefore)
            {
                broken ??= Missed;
            }

            if (entry.Odometer is { } odometer)
            {
                inMiles = odometer.InMiles;
                if (started && odometer.Kilometres < highest)
                {
                    broken ??= "The mileage is lower than at an earlier fill-up. Check both.";
                }

                highest = odometer.Kilometres;
            }

            if (!fuel.IsFull)
            {
                _results[entry.EntryId] = No("Not a full tank. Its fuel is counted at the next full tank.");
                continue;
            }

            if (entry.Odometer is null)
            {
                _results[entry.EntryId] = No("There is no mileage. Its fuel is counted at the next full tank with a mileage.");
                continue;
            }

            decimal distance = highest - lastFull;
            FuelResult result = !started ? No("The first full tank. The next full tank gives a result.")
                : broken is not null ? No(broken)
                : distance == 0 ? No("The mileage is the same as at the last full tank. Check both.")
                : new FuelResult(distance, litres, inMiles, null);
            _results[entry.EntryId] = result;
            if (result.WhyNot is null)
            {
                allKilometres += distance;
                allLitres += litres;
                _count++;
            }

            (started, lastFull, litres, broken) = (true, highest, 0, null);
        }

        _all = _count == 0 ? null : new FuelResult(allKilometres, allLitres, inMiles, null);
    }

    /// <summary>The distance with a known fuel use.</summary>
    public decimal Kilometres => _all?.Kilometres ?? 0;

    /// <summary>All fuel over all distance with a known fuel use, so a long trip counts more than a short one.</summary>
    public decimal? LitresPer100Km => _all?.LitresPer100Km;

    public string Summary => _all is null
        ? "Add two fill-ups with a full tank and the mileage. Then the fuel use is shown here."
        : string.Create(CultureInfo.InvariantCulture, $"{_all.Text}, from {_count} full {(_count == 1 ? "tank" : "tanks")}");

    public FuelResult this[string entryId] => _results[entryId];

    /// <summary>The fill-ups of one car, in any order. Other entries are left out.</summary>
    public static FuelUse Of(IEnumerable<VehicleHistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        return new FuelUse(entries);
    }

    private static FuelResult No(string why) => new(null, null, false, why);
}
