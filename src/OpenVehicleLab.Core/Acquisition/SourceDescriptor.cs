using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

public sealed record SourceDescriptor
{
    public SourceDescriptor(
        Provenance provenance,
        string schemaVersion = "1.0",
        int maxPayloadBytes = EvidenceLimits.MaxRawPayloadBytes,
        long? expectedObservationCount = null
    )
    {
        ArgumentNullException.ThrowIfNull(provenance);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxPayloadBytes, 0);
        if (expectedObservationCount is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedObservationCount),
                expectedObservationCount,
                "Expected observation count must not be negative."
            );
        }

        Provenance = provenance;
        SchemaVersion = DomainValidation.ValidateIdentifier(schemaVersion, nameof(schemaVersion));
        MaxPayloadBytes = maxPayloadBytes;
        ExpectedObservationCount = expectedObservationCount;
    }

    public Provenance Provenance { get; }
    public string SchemaVersion { get; }
    public int MaxPayloadBytes { get; }
    /// <summary>Exact observation count for a declared finite scope, or null if unavailable. Count equality alone does not establish coverage.</summary>
    public long? ExpectedObservationCount { get; }
}
