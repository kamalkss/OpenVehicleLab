namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Distinct passive CAN bench acceptance verdict separating wire/CRC integrity
/// from experiment-level telemetry (bus errors, drops, and closing heartbeat alignment).
/// </summary>
public sealed record PassiveBenchVerdict(
    bool Passed,
    bool HasExperimentVeto,
    bool HasBusErrors,
    ulong BusErrorCount,
    ulong DroppedRingFrames,
    ulong TwaiRxMissedCount,
    ulong TwaiRxOverrunCount,
    string? FailureReason);
