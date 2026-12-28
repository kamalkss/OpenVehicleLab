namespace OpenVehicleLab.Protocol.Messages;

public sealed record ClockHeartbeatMessage(
    ulong EmittedObservations,
    ulong DroppedRingFrames,
    uint TwaiRxMissedCount,
    uint TwaiRxOverrunCount,
    uint TwaiBusErrorCount,
    uint QueueHighWatermark) : WireMessage;
