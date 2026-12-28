using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Adapter evidence that is not a measurement (ADR 0003): a failed-exchange transcript or a failed discovery reply.
/// Persisted as <c>RecordKind.EvidenceRecord</c>. It is never counted as a committed observation.
/// </summary>
public sealed record EvidenceEvent : SourceEvent
{
    public EvidenceEvent(ClockTimestamp timestamp, OwnedBytes payload, string? channel = null, long? sourceSequence = null)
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
