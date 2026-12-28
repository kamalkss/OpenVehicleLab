using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Immutable lifecycle and progress snapshot of one bounded passive CAN capture run.
/// Separates provisional wire observations from the confirmed SQLite commit cursor.
/// </summary>
public sealed record PassiveCanCaptureSnapshot(
    PassiveCanCaptureState State,
    long GenerationId,
    string SessionId,
    bool StartSent,
    bool StopSent,
    long HostDeliveredBytes,
    long CommittedCursor,
    int CommittedObservationCount,
    int CommittedQualityEventCount,
    int ProvisionalFrameCount,
    long KnownLostCount,
    bool HasUnknownLoss,
    bool HasUnknownTail,
    CompletenessStatus? Completeness,
    OperationalOutcome? OperationalOutcome,
    RuntimeSessionState? FinalRuntimeState,
    bool FinalizationConfirmed,
    TimeSpan CaptureDuration,
    string? FailureDetail,
    PassiveBenchVerdict? BenchVerdict);
