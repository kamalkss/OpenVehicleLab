using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Time;

/// <summary>
/// Continuous timing domain registered before dependent observations are admitted.
/// </summary>
public sealed record ClockSegment
{
    public ClockSegment(
        int segmentId,
        string sourceId,
        string clockKind,
        long tickFrequencyHz,
        string? bootId = null,
        long? resolutionTicks = null,
        long? mappingUncertaintyNs = null
    )
    {
        if (segmentId <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(segmentId),
                segmentId,
                "Segment ID must be positive."
            );
        }

        if (tickFrequencyHz <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tickFrequencyHz),
                tickFrequencyHz,
                "Tick frequency must be positive."
            );
        }

        if (resolutionTicks is <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(resolutionTicks),
                resolutionTicks,
                "Resolution ticks must be positive when specified."
            );
        }

        if (mappingUncertaintyNs is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(mappingUncertaintyNs),
                mappingUncertaintyNs,
                "Mapping uncertainty must not be negative."
            );
        }

        SegmentId = segmentId;
        SourceId = DomainValidation.ValidateIdentifier(sourceId, nameof(sourceId));
        ClockKind = DomainValidation.ValidateIdentifier(clockKind, nameof(clockKind));
        TickFrequencyHz = tickFrequencyHz;
        BootId = DomainValidation.ValidateOptionalIdentifier(bootId, nameof(bootId));
        ResolutionTicks = resolutionTicks;
        MappingUncertaintyNs = mappingUncertaintyNs;
    }

    public int SegmentId { get; }
    public string SourceId { get; }
    public string ClockKind { get; }
    public long TickFrequencyHz { get; }
    public string? BootId { get; }
    public long? ResolutionTicks { get; }
    public long? MappingUncertaintyNs { get; }
}
