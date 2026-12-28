using System.Collections.Immutable;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Assembly;

public enum RecordKind : byte
{
    SyntheticSample = 1,
    RawBytes = 2,
    QualityEvent = 3,

    /// <summary>
    /// Adapter evidence that is not a measurement: failed-exchange transcripts and failed discovery replies (ADR 0003).
    /// Stored separately from observations and never counted in CommittedObservationCount. Payload is a RawBytes-shaped blob.
    /// </summary>
    EvidenceRecord = 4,
}
