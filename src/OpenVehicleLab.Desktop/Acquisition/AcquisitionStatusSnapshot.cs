using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Immutable, multi-dimensional truthfulness snapshot published by <see cref="AcquisitionTruthfulnessTracker"/>.
/// Separates source kind, adapter lifecycle, session finalization, session-level persistence,
/// preview-vs-commit discrepancies, and navigation eligibility so live previews can never be mistaken for durable evidence.
/// </summary>
public sealed record AcquisitionStatusSnapshot(
    AcquisitionSourceKind SourceKind,
    ElmAcquisitionState LifecycleState,
    AcquisitionPersistenceState PersistenceState,
    bool IsTerminal,
    string? WorkspaceRoot,
    string? SessionId,
    bool? FinalizationConfirmed,
    CompletenessStatus? Completeness,
    RuntimeSessionState? FinalRuntimeState,
    OperationalOutcome? OperationalOutcome,
    ImmutableArray<string> CompletenessReasons,
    int LivePreviewObservationCount,
    int? CommittedObservationCount,
    long? KnownLostCount,
    bool? HasUnknownLoss,
    RecordingProgressConfidence? ProgressConfidence,
    bool HasAmbiguousCommit,
    bool HasPreviewVsCommitDiscrepancy,
    string? FailureDetail,
    string LifecycleBannerText,
    string FinalizationBannerText,
    string PersistenceBannerText,
    string SourceBannerText,
    AcquisitionNavigationEligibility Navigation);
