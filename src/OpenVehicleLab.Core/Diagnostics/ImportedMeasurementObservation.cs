using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Persisted ReportedSample observation replayed from SQLite (RecordKind.SyntheticSample, e.g. CSV FileImport
/// or synthetic generator), preserving session provenance without fabricating raw ECU payloads.
/// </summary>
public sealed record ImportedMeasurementObservation(
    string SignalId,
    string? Unit,
    CapabilityAvailability Availability,
    SampleValidity Validity,
    FixedPointValue? Value,
    long AppendIndex,
    int ClockSegmentId,
    long TimestampTicks,
    long? SourceSequence,
    string? Channel,
    EvidenceOrigin Origin = EvidenceOrigin.Unknown,
    AcquisitionMethod AcquisitionMethod = AcquisitionMethod.FileImport,
    ProvenanceVerification Verification = ProvenanceVerification.Unverified);
