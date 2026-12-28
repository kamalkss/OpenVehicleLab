using OpenVehicleLab.Core.Recording;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Result returned by <see cref="PassiveCanCaptureWorkflow.RunAsync"/>.
/// </summary>
public sealed record PassiveCanCaptureResult(
    RecordingResult Recording,
    bool TriggerSent,
    bool StopSent,
    long HostDeliveredBytes,
    TimeSpan TriggerToRecordingDuration,
    PassiveCanCaptureState TerminalState,
    PassiveBenchVerdict BenchVerdict);
