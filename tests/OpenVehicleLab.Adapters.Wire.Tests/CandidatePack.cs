using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>An invented v2 pack: one candidate and one verified signal of the engine module.</summary>
internal static class CandidatePack
{
    public static string Json(string candidateTx = "7E0", string candidateRx = "7E8", string? calibration = null)
    {
        static string Signal(string id, string identifier, string tx, string rx, int level, string state) => $$"""
            {"signalId":"{{id}}","displayName":"{{id}}","vehicleSystem":"Test","serviceId":"21","dataIdentifier":"{{identifier}}",
             "expectedMinPayloadBytes":1,"byteOffset":0,"byteLength":1,"isSigned":false,"byteOrder":"BigEndian","scale":1,
             "offset":-40,"unit":"degC","sourceReference":"test","sourceTier":3,"level":{{level}},"verificationState":"{{state}}",
             "txCanId":"{{tx}}","rxCanId":"{{rx}}"}
            """;
        string bound = calibration is null ? string.Empty : $"\"calibrationRestriction\":\"{calibration}\",";
        return $$"""
            {"formatVersion":"ovl.vehicle-def.v2","definitionId":"test-pack","definitionVersion":"1","manufacturer":"Synthetic",
             "model":"Demo",{{bound}}"verificationStatus":"Candidate","licenseNotice":"test","signals":[
             {{Signal("test.candidate", "01", candidateTx, candidateRx, 0, "Candidate")}},
             {{Signal("test.verified", "02", "7E0", "7E8", 3, "IndependentlyExperimentallyVerified")}}]}
            """;
    }

    public static VehicleDefinitionValidationResult Load(string? json = null)
    {
        VehicleDefinitionValidationResult result = VehicleDefinitionLoader.LoadFromJson(
            json ?? Json(), new VehicleApplicabilityProfile("car", "1.0", manufacturer: "Synthetic", model: "Demo"));
        return result;
    }
}
