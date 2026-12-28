using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

public sealed record QualityEvent : SourceEvent
{
    public QualityEvent(
        ClockTimestamp timestamp,
        QualityKind kind,
        string stage,
        long? knownCount = null,
        string? channel = null,
        long? sourceSequence = null,
        long? sequenceStart = null,
        long? sequenceEnd = null
    )
    {
        if (!timestamp.IsInitialized)
        {
            throw new ArgumentException("ClockTimestamp must be initialized.", nameof(timestamp));
        }

        if (knownCount is < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(knownCount),
                knownCount,
                "Known count must not be negative."
            );
        }

        if (
            sequenceStart.HasValue
            && sequenceEnd.HasValue
            && sequenceEnd.Value < sequenceStart.Value
        )
        {
            throw new ArgumentException(
                "Sequence end must be greater than or equal to sequence start.",
                nameof(sequenceEnd)
            );
        }

        QualityKind validatedKind = DomainValidation.ValidateDefinedEnum(kind, nameof(kind));
        if (validatedKind == QualityKind.KnownGap)
        {
            if (knownCount is null or <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(knownCount),
                    knownCount,
                    "KnownGap must specify a positive knownCount (>= 1)."
                );
            }

            if (sequenceStart.HasValue && sequenceEnd.HasValue)
            {
                long rangeCount = checked(sequenceEnd.Value - sequenceStart.Value + 1);
                if (rangeCount != knownCount.Value)
                {
                    throw new ArgumentException(
                        $"KnownGap knownCount ({knownCount.Value}) does not match contiguous sequence range [{sequenceStart.Value}..{sequenceEnd.Value}] ({rangeCount}).",
                        nameof(knownCount)
                    );
                }
            }
        }

        if (validatedKind == QualityKind.UnknownGap && knownCount.HasValue)
        {
            throw new ArgumentException(
                "UnknownGap must have null knownCount; unknown loss cannot be represented as a number.",
                nameof(knownCount)
            );
        }

        Timestamp = timestamp;
        Kind = validatedKind;
        Stage = DomainValidation.ValidateIdentifier(stage, nameof(stage));
        KnownCount = knownCount;
        Channel = DomainValidation.ValidateOptionalIdentifier(channel, nameof(channel));
        SourceSequence = sourceSequence;
        SequenceStart = sequenceStart;
        SequenceEnd = sequenceEnd;
    }

    public ClockTimestamp Timestamp { get; }
    public QualityKind Kind { get; }
    public string Stage { get; }
    public long? KnownCount { get; }
    public string? Channel { get; }
    public long? SourceSequence { get; }
    public long? SequenceStart { get; }
    public long? SequenceEnd { get; }
}
