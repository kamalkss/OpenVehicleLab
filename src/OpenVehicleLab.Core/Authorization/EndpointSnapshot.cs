namespace OpenVehicleLab.Core.Authorization;

/// <summary>
/// One enumerated serial endpoint as seen without opening it. <paramref name="DeviceIdentity"/> is an opaque,
/// owner-recorded identity string (null when the platform cannot supply one). <paramref name="ArrivalStamp"/> is an
/// opaque value that changes whenever the device re-arrives (replug, re-enumeration).
/// <paramref name="ObservedRole"/> is what the device itself looks like, whatever a grant calls it (null when unknown).
/// </summary>
public sealed record EndpointSnapshot(string PortName, string? DeviceIdentity, string ArrivalStamp, DeviceRole? ObservedRole = null);
