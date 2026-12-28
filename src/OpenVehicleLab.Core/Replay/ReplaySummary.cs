using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Core.Replay;

public sealed record ReplaySummary(
    string SessionId,
    EvidenceOrigin Origin,
    AcquisitionMethod AcquisitionMethod,
    string SchemaVersion,
    string CanonicalVersion,
    RuntimeSessionState RuntimeState,
    OperationalOutcome OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons,
    long CommitCursor,
    int ClockSegmentCount,
    long ObservationCount,
    long QualityEventCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    bool HasUnknownTail,
    string EvidenceDigest,
    string? DecoderId,
    string? DecoderVersion,
    string? DefinitionId,
    string? DefinitionVersion,
    string? InterpretationDigest,
    long InterpretedRecordCount,
    long FailedInterpretationCount
);
