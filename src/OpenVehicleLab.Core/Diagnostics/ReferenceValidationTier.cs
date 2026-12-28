namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit distinction between user-designated references and independently reviewed/validated baselines.</summary>
public enum ReferenceValidationTier
{
    UserDesignated = 0,
    IndependentlyReviewed = 1,
    IndependentlyValidatedApplicable = 2,
}
