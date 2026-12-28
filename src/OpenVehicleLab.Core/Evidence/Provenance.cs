using System.Collections.Immutable;
using System.Text;

namespace OpenVehicleLab.Core.Evidence;

/// <summary>
/// Immutable provenance metadata describing where evidence came from and how it was acquired.
/// </summary>
public sealed record Provenance
{
    public Provenance(
        EvidenceOrigin origin,
        AcquisitionMethod acquisitionMethod,
        ProvenanceVerification verification,
        string sourceId,
        string sourceVersion,
        string? generatorId = null,
        string? generatorVersion = null,
        string? scenarioId = null,
        string? scenarioVersion = null,
        string? scenarioContentHash = null,
        ulong? seed = null
    )
    {
        Origin = DomainValidation.ValidateDefinedEnum(origin, nameof(origin));
        AcquisitionMethod = DomainValidation.ValidateDefinedEnum(
            acquisitionMethod,
            nameof(acquisitionMethod)
        );
        Verification = DomainValidation.ValidateDefinedEnum(verification, nameof(verification));
        if (
            AcquisitionMethod == AcquisitionMethod.FileImport
            && Verification == ProvenanceVerification.Verified
        )
        {
            throw new ArgumentException(
                "File import alone cannot assert Verified physical provenance.",
                nameof(verification)
            );
        }

        if (Origin == EvidenceOrigin.Unknown && Verification == ProvenanceVerification.Verified)
        {
            throw new ArgumentException(
                "Unknown origin cannot be marked Verified.",
                nameof(verification)
            );
        }

        SourceId = DomainValidation.ValidateIdentifier(sourceId, nameof(sourceId));
        SourceVersion = DomainValidation.ValidateIdentifier(sourceVersion, nameof(sourceVersion));
        GeneratorId = DomainValidation.ValidateOptionalIdentifier(generatorId, nameof(generatorId));
        GeneratorVersion = DomainValidation.ValidateOptionalIdentifier(
            generatorVersion,
            nameof(generatorVersion)
        );
        ScenarioId = DomainValidation.ValidateOptionalIdentifier(scenarioId, nameof(scenarioId));
        ScenarioVersion = DomainValidation.ValidateOptionalIdentifier(
            scenarioVersion,
            nameof(scenarioVersion)
        );
        ScenarioContentHash = DomainValidation.ValidateOptionalText(
            scenarioContentHash,
            nameof(scenarioContentHash)
        );
        Seed = seed;
    }

    public EvidenceOrigin Origin { get; }
    public AcquisitionMethod AcquisitionMethod { get; }
    public ProvenanceVerification Verification { get; }
    public string SourceId { get; }
    public string SourceVersion { get; }
    public string? GeneratorId { get; }
    public string? GeneratorVersion { get; }
    public string? ScenarioId { get; }
    public string? ScenarioVersion { get; }
    public string? ScenarioContentHash { get; }
    public ulong? Seed { get; }
}
