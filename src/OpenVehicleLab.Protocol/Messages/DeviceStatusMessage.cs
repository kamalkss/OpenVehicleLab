namespace OpenVehicleLab.Protocol.Messages;

public sealed record DeviceStatusMessage(
    ulong EmittedObservations,
    ulong DroppedObservations,
    uint QueueHighWatermark,
    WireDeviceState DeviceState) : WireMessage;
