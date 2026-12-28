using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

public sealed record RawObservationEvent : SourceEvent
{
    public RawObservationEvent(
        ClockTimestamp timestamp,
        OwnedBytes payload,
        string? channel = null,
        long? sourceSequence = null
    )
    {
        if (!timestamp.IsInitialized)
        {
            throw new ArgumentException("ClockTimestamp must be initialized.", nameof(timestamp));
        }

        ArgumentNullException.ThrowIfNull(payload);
        Timestamp = timestamp;
        Payload = payload;
        Channel = DomainValidation.ValidateOptionalIdentifier(channel, nameof(channel));
        SourceSequence = sourceSequence;
    }

    public ClockTimestamp Timestamp { get; }
    public OwnedBytes Payload { get; }
    public string? Channel { get; }
    public long? SourceSequence { get; }
}
