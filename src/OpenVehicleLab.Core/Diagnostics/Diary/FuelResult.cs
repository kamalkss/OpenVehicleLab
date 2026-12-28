using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>Fuel use since the last full tank, or why there is none.</summary>
public sealed record FuelResult(decimal? Kilometres, decimal? Litres, bool InMiles, string? WhyNot)
{
    private const decimal LitresPerUkGallon = 4.54609m;

    public decimal? LitresPer100Km => Litres * 100 / Kilometres;

    /// <summary>With the UK gallon, which is larger than the US one.</summary>
    public decimal? MilesPerGallon => Kilometres / Odometer.KilometresPerMile / (Litres / LitresPerUkGallon);

    public string Text => WhyNot ?? string.Create(
        CultureInfo.InvariantCulture,
        $"{LitresPer100Km:0.0} L/100 km ({MilesPerGallon:0.0} mpg UK) over {(InMiles ? Kilometres / Odometer.KilometresPerMile : Kilometres):#,0} {(InMiles ? "miles" : "km")}");
}
