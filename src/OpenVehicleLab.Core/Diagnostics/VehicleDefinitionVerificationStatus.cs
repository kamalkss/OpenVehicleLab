namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Verification pedigree claimed by a local vehicle definition pack or signal entry.</summary>
public enum VehicleDefinitionVerificationStatus
{
    SyntheticFixture = 0,
    Candidate = 1,
    Verified = 2,
}
