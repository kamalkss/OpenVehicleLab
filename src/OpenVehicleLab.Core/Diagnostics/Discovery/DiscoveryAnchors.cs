using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>The standard readings that unknown bytes are compared with.</summary>
public static class DiscoveryAnchors
{
    public static ImmutableArray<string> Signals { get; } = ["obd.engine_speed", "obd.vehicle_speed", "obd.coolant_temp", "obd.throttle_position"];
}
