namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Compares what the modules said, without the vehicle number, with the car that was chosen. It only words a note: it
/// never changes the choice, and never says which car this is for certain.
/// </summary>
public static class VehicleCarMatcher
{
    /// <summary>Null when nothing clearly disagrees, or nothing suggests a family.</summary>
    public static string? Note(VehicleFingerprint fingerprint, VehicleApplicabilityProfile selected)
    {
        ArgumentNullException.ThrowIfNull(fingerprint);
        ArgumentNullException.ThrowIfNull(selected);
        bool denso = fingerprint.EcuSupplierFamily == "Denso";
        bool keihin = fingerprint.EcuSupplierFamily == "Keihin";
        string? maker = selected.Manufacturer;
        if (string.IsNullOrWhiteSpace(maker))
        {
            string? family = denso && fingerprint.CanIdWidth == "11-bit" ? "a Toyota or Lexus" : keihin ? "a Honda" : null;
            return family is null ? null
                : $"The modules answer like those of {family}. No car is chosen. Choose the car, if it is one of the supported ones.";
        }

        bool toyota = maker.Equals("Toyota", StringComparison.OrdinalIgnoreCase) || maker.Equals("Lexus", StringComparison.OrdinalIgnoreCase);
        bool honda = maker.Equals("Honda", StringComparison.OrdinalIgnoreCase);
        string? seen = toyota && fingerprint.CanIdWidth == "29-bit" ? "modules answered with 29-bit addresses"
            : toyota && keihin ? "the software numbers look like a Honda supplier's"
            : honda && denso && fingerprint.CanIdWidth == "11-bit" ? "the modules look like a Toyota's or Lexus's"
            : null;
        return seen is null ? null
            : $"The chosen car is a {maker}, but {seen}. Please confirm the car choice. Nothing was changed.";
    }
}
