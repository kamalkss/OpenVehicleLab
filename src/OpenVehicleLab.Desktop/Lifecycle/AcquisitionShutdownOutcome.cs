using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Explicit outcome reported by <see cref="AcquisitionLifecycleController.ShutdownAsync"/>.
/// </summary>
public sealed record AcquisitionShutdownOutcome(
    AcquisitionLifecycleState StateAtShutdownStart,
    AcquisitionLifecycleState FinalState,
    bool CompletedWithinBudget,
    bool FinalizationConfirmed,
    bool RequiresRecoveryInspection,
    string? SessionId,
    RecordingResult? RecordingResult,
    string? FailureDetail);
