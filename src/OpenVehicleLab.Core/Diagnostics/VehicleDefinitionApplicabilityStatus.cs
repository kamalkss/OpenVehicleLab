namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of evaluating a validated vehicle definition pack against the active VehicleApplicabilityProfile.</summary>
public enum VehicleDefinitionApplicabilityStatus
{
    InvalidDefinition = 0,
    InsufficientVehicleInfo = 1,
    Incompatible = 2,
    CandidateApplicable = 3,
    VerifiedApplicable = 4,
}
