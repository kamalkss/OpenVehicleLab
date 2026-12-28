using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

public sealed record SampleObservationEvent : SourceEvent
{
    public SampleObservationEvent(
        ClockTimestamp timestamp,
        SampleMeasurement measurement,
        string? channel = null,
        long? sourceSequence = null
    )
    {
        if (!timestamp.IsInitialized)
        {
            throw new ArgumentException("ClockTimestamp must be initialized.", nameof(timestamp));
        }

        ArgumentNullException.ThrowIfNull(measurement);
        Timestamp = timestamp;
        Measurement = measurement;
        Channel = DomainValidation.ValidateOptionalIdentifier(channel, nameof(channel));
        SourceSequence = sourceSequence;
    }

    public ClockTimestamp Timestamp { get; }
    public SampleMeasurement Measurement { get; }
    public string? Channel { get; }
    public long? SourceSequence { get; }
}
