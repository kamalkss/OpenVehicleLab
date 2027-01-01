using System.IO;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Car.Enhanced;

/// <summary>Loads a person's own local definition pack and says whether it applies to the chosen car.</summary>
internal static class EnhancedPack
{
    /// <param name="confirmed">The person says the pack is for the connected car. Nothing about the car is read to check it.</param>
    /// <exception cref="InvalidOperationException">The pack cannot be used; the message says why.</exception>
    public static VehicleDefinitionValidationResult Load(string path, CarProfile car, bool confirmed)
    {
        ArgumentNullException.ThrowIfNull(car);
        VehicleDefinitionValidationResult read = VehicleDefinitionLoader.LoadFromFile(path);
        if (read is not { IsValid: true, Pack: { } pack })
        {
            throw new InvalidOperationException($"The definition pack could not be read: {read.ApplicabilitySummary}");
        }

        if (!confirmed)
        {
            throw new InvalidOperationException("First tick that this pack is for the connected car.");
        }

        // A listed car brings its own make, model and year, so a pack for another car is refused. For a car of any make
        // the person's tick is all there is.
        var profile = new VehicleApplicabilityProfile(
            "person-confirmed", "1.0",
            car.IsGeneric ? pack.Manufacturer : car.Manufacturer,
            car.IsGeneric ? pack.Model : car.Model,
            car.IsGeneric ? pack.ModelYearMin ?? pack.ModelYearMax : car.ModelYear,
            pack.Market,
            pack.Engine,
            ecuIdentity: pack.EcuIdentity,
            calibration: pack.CalibrationRestriction,
            diagnosticProtocol: pack.DiagnosticProtocol);
        VehicleDefinitionValidationResult result = VehicleDefinitionEvaluator.Evaluate(pack, profile);
        return VehicleDefinitionEvaluator.AllowsDecoding(result.ApplicabilityStatus)
            ? result
            : throw new InvalidOperationException(result.ApplicabilitySummary);
    }
}
