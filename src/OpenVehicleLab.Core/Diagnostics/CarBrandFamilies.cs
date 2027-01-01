using System.Collections.Frozen;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// The names of the make groups. A group is what a person chose for a generic car: it is never read from the car and
/// never counts as verified.
/// </summary>
public static class CarBrandFamilies
{
    private const string Chosen = " (chosen by you)";
    private const string GenericScenario = "car-generic-obd2";

    private static readonly FrozenDictionary<CarBrandFamily, string> Names = new Dictionary<CarBrandFamily, string>
    {
        [CarBrandFamily.Generic] = "Any make (standard OBD-II only)",
        [CarBrandFamily.ToyotaLexus] = "Toyota / Lexus",
        [CarBrandFamily.HondaAcura] = "Honda / Acura",
        [CarBrandFamily.MazdaFordEu] = "Mazda / Ford Europe",
        [CarBrandFamily.NissanSubaruMitsubishiSuzuki] = "Nissan / Subaru / Mitsubishi / Suzuki",
        [CarBrandFamily.Vag] = "VAG group",
        [CarBrandFamily.BmwMini] = "BMW / Mini",
        [CarBrandFamily.MercedesBenz] = "Mercedes-Benz",
        [CarBrandFamily.VolvoPsaRenaultFiat] = "Volvo / PSA / Renault / Fiat",
    }.ToFrozenDictionary();

    public static string Name(CarBrandFamily family) => Names[family];

    /// <summary>The group a car's maker name stands for. A name that is not listed is the generic group.</summary>
    public static CarBrandFamily FromManufacturer(string? manufacturer) => manufacturer switch
    {
        null => CarBrandFamily.Generic,
        "Toyota" or "Lexus" => CarBrandFamily.ToyotaLexus,
        "Honda" => CarBrandFamily.HondaAcura,
        _ => Names.FirstOrDefault(n => n.Key != CarBrandFamily.Generic && manufacturer == n.Value + Chosen).Key,
    };

    /// <summary>The car a recording of a generic car is about, or null when it is not one.</summary>
    public static VehicleApplicabilityProfile? ProfileFromScenario(string? scenarioId)
    {
        if (scenarioId is null || !scenarioId.StartsWith(GenericScenario, StringComparison.Ordinal))
        {
            return null;
        }

        string rest = scenarioId[GenericScenario.Length..];
        CarBrandFamily family = CarBrandFamily.Generic;
        if (rest.StartsWith('.'))
        {
            string token = rest[1..].Split('-')[0];
            family = Names.Keys.FirstOrDefault(f => f != CarBrandFamily.Generic && Token(f) == token);
            if (family == CarBrandFamily.Generic)
            {
                return null;
            }
        }
        else if (rest.Length > 0 && rest[0] != '-')
        {
            return null;
        }

        return new("generic-obd2", "1.0", family == CarBrandFamily.Generic ? null : Name(family) + Chosen);
    }

    /// <summary>The short name used in a recording's scenario name.</summary>
    internal static string Token(CarBrandFamily family) => family.ToString().ToLower(CultureInfo.InvariantCulture);
}
