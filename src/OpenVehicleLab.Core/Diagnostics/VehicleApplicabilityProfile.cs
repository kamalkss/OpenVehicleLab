using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Versioned vehicle and ECU applicability identity. Missing attributes remain null/unknown rather than guessed.
/// </summary>
public sealed record VehicleApplicabilityProfile
{
    public VehicleApplicabilityProfile(
        string profileId,
        string profileVersion,
        string? manufacturer = null,
        string? model = null,
        int? modelYear = null,
        string? market = null,
        string? engine = null,
        string? transmission = null,
        string? ecuIdentity = null,
        string? calibration = null,
        string? diagnosticProtocol = null,
        bool isVerified = false)
    {
        ProfileId = DomainValidation.ValidateIdentifier(profileId, nameof(profileId));
        ProfileVersion = DomainValidation.ValidateIdentifier(profileVersion, nameof(profileVersion));
        Manufacturer = DomainValidation.ValidateOptionalText(manufacturer, nameof(manufacturer));
        Model = DomainValidation.ValidateOptionalText(model, nameof(model));
        ModelYear = modelYear;
        Market = DomainValidation.ValidateOptionalText(market, nameof(market));
        Engine = DomainValidation.ValidateOptionalText(engine, nameof(engine));
        Transmission = DomainValidation.ValidateOptionalText(transmission, nameof(transmission));
        EcuIdentity = DomainValidation.ValidateOptionalText(ecuIdentity, nameof(ecuIdentity));
        Calibration = DomainValidation.ValidateOptionalText(calibration, nameof(calibration));
        DiagnosticProtocol = DomainValidation.ValidateOptionalText(diagnosticProtocol, nameof(diagnosticProtocol));
        IsVerified = isVerified;
    }

    public static VehicleApplicabilityProfile Unknown { get; } = new("unknown", "1.0");

    public string ProfileId { get; }
    public string ProfileVersion { get; }
    public string? Manufacturer { get; }
    public string? Model { get; }
    public int? ModelYear { get; }
    public string? Market { get; }
    public string? Engine { get; }
    public string? Transmission { get; }
    public string? EcuIdentity { get; }
    public string? Calibration { get; }
    public string? DiagnosticProtocol { get; }
    public bool IsVerified { get; }
}
