using System.Collections.Immutable;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Assembly;

public sealed record AssembledRecord(
    long AppendIndex,
    RecordKind Kind,
    ClockTimestamp Timestamp,
    string? Channel,
    long? SourceSequence,
    SampleMeasurement? Sample,
    OwnedBytes? RawPayload,
    QualityEvent? Quality
);
