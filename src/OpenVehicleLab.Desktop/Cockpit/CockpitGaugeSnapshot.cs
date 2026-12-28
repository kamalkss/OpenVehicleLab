using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Cockpit;

/// <summary>All cockpit values of one moment.</summary>
/// <param name="IsAdapterVoltage">True when the voltage is the adapter's own, because no module voltage was read.</param>
internal sealed record CockpitGaugeSnapshot(
    CockpitReading EngineRpm,
    CockpitReading CoolantTemp,
    CockpitReading LtftBank1,
    CockpitReading LtftBank2,
    CockpitReading WidebandLambda,
    CockpitReading FuelRailPressure,
    CockpitReading BatteryVoltage,
    ImmutableArray<CylinderMisfireCount> CylinderMisfires,
    bool IsAdapterVoltage = false);
