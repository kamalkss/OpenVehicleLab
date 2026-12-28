using System.Collections.Immutable;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Recording;

public sealed record RecordingResult(
    string SessionId,
    RuntimeSessionState FinalRuntimeState,
    OperationalOutcome OperationalOutcome,
    CompletenessStatus Completeness,
    ImmutableArray<string> CompletenessReasons,
    long CommittedCursor,
    int CommittedObservationCount,
    int CommittedQualityEventCount,
    int ClockSegmentCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    string? FailureDetail,
    bool FinalizationConfirmed = false,
    RuntimeSessionState? ConfirmedPersistedState = null,
    bool HasAmbiguousCommit = false,
    RecordingProgressConfidence ProgressConfidence = RecordingProgressConfidence.Acknowledged
);
