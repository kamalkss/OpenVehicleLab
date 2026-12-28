using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Derived;

/// <summary>
/// The versioned calculations and their fixed limits. The limits decide only whether a value can be calculated. None of
/// them says that a car is good or bad.
/// </summary>
public static class DerivedSignalCatalog
{
    public const string TotalFuelTrimBank1 = "calc.total_fuel_trim_bank1";
    public const string TotalFuelTrimBank2 = "calc.total_fuel_trim_bank2";
    public const string FuelTrimBankDelta = "calc.fuel_trim_bank_delta";
    public const string CoolantWarmupRate = "calc.coolant_warmup_rate";
    public const string ChargingVoltageDelta = "calc.charging_voltage_delta";
    public const string SupplyVoltageDrop = "calc.supply_voltage_drop";
    public const string O2UpstreamSwitchingRate = "calc.o2_upstream_switching_rate";
    public const string O2DownstreamVariance = "calc.o2_downstream_variance";
    public const string MafVsSpeedDensityRatio = "calc.maf_vs_speed_density_ratio";
    public const string PedalThrottleTrackingDelta = "calc.pedal_throttle_tracking_delta";
    public const string TorqueConverterSlip = "calc.torque_converter_slip";

    /// <summary>
    /// The id a vehicle definition must use for turbine speed, in rpm. No definition in this repository has it yet.
    /// </summary>
    public const string TurbineSpeedSignalId = "transmission.turbine_speed";

    /// <summary><see cref="DerivedSignalSample.Subject"/> of an air-flow value that uses measured manifold pressure.</summary>
    public const string ManifoldSubject = "manifold pressure";

    /// <summary>
    /// The same value worked out from load. Load often comes from the air flow sensor itself, so this value cannot check it.
    /// </summary>
    public const string LoadSubject = "barometric pressure and load";

    internal const string RelativeThrottleSubject = "relative throttle";
    internal const string EngineSpeed = "obd.engine_speed";
    internal const string Coolant = "obd.coolant_temp";
    internal const string ModuleVoltage = "obd.control_module_voltage";
    internal const string AdapterVoltage = "at.read_voltage";
    internal const string OxygenSensor = ObdOxygenSensorReading.DecoderId;
    internal const string FuelSystem = ObdFuelSystemStatus.DecoderId;
    internal const string MassAirFlow = "obd.maf_air_flow";
    internal const string ManifoldPressure = "obd.intake_manifold_abs_pressure";
    internal const string IntakeAir = "obd.intake_air_temp";
    internal const string Barometer = "obd.barometric_pressure";
    internal const string CalculatedLoad = "obd.calculated_engine_load";
    internal const string RelativePedal = "obd.relative_accelerator_pedal_position";
    internal const string RelativeThrottle = "obd.relative_throttle_position";
    internal const string AbsoluteThrottle = "obd.throttle_position";

    internal const decimal RunningRpm = 400m;
    internal const decimal IdleTopRpm = 1_000m;
    internal const decimal FastLowestRpm = 2_200m;
    internal const decimal FastHighestRpm = 2_800m;
    internal const decimal WarmCoolantDegC = 70m;
    internal const decimal SwitchingMidpointVolts = 0.45m;
    internal const decimal MinSwitchingSampleRateHz = 3.0m;
    internal const int MinOxygenSensorSamples = 10;
    internal const int MinWarmupSeconds = 60;

    /// <summary>A longer silence in engine speed could hide a stop and restart, so it ends a running stretch.</summary>
    internal const int MaxEngineSpeedSilenceSeconds = 30;

    private const string Version = "1.0.0";
    private static readonly TimeSpan DefaultSkew = TimeSpan.FromSeconds(2);

    public static ImmutableArray<DerivedSignalDefinition> All { get; } =
    [
        new(TotalFuelTrimBank1, "Total fuel trim, bank 1", Version, "%",
            ["obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1"], DefaultSkew,
            "Short-term plus long-term trim. Exact."),

        new(TotalFuelTrimBank2, "Total fuel trim, bank 2", Version, "%",
            ["obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2"], DefaultSkew,
            "Short-term plus long-term trim. Exact."),

        new(FuelTrimBankDelta, "Fuel trim difference between banks", Version, "%",
            ["obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1",
             "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2"], DefaultSkew,
            "Size of total trim bank 1 minus total trim bank 2. All four readings must fit in the allowed time. Exact."),

        new(CoolantWarmupRate, "Coolant warm-up rate", Version, "degC/min",
            [Coolant, EngineSpeed], DefaultSkew,
            "Last minus first coolant temperature, per minute, over the longest stretch with the engine at 400 rpm or more. " +
            "Needs 60 s or more. Rounded to 0.0001."),

        new(ChargingVoltageDelta, "Module voltage spread, engine running", Version, "V",
            [ModuleVoltage, EngineSpeed], DefaultSkew,
            "Highest minus lowest module voltage with the engine at 400 rpm or more. Exact."),

        new(SupplyVoltageDrop, "Voltage difference, adapter to module", Version, "V",
            [AdapterVoltage, ModuleVoltage], DefaultSkew,
            "Adapter voltage minus module voltage. Exact."),

        new(O2UpstreamSwitchingRate, "Upstream oxygen sensor crossing rate", Version, "Hz",
            [OxygenSensor], TimeSpan.FromSeconds(1),
            "Crossings of 0.45 V per second, narrow-range upstream sensors only. One full rich and lean cycle has two crossings. " +
            "Needs 10 readings without a break, at 3 or more per second. Rounded to 0.0001."),

        new(O2DownstreamVariance, "Downstream oxygen sensor voltage spread", Version, "V",
            [OxygenSensor, Coolant, FuelSystem], DefaultSkew,
            "Highest minus lowest voltage (not a statistical variance) with coolant at 70 degC or more and every reported fuel " +
            "system in normal closed loop. Needs 10 readings. Exact."),

        new(MafVsSpeedDensityRatio, "Air flow against speed and density", Version, "L",
            [MassAirFlow, EngineSpeed, ManifoldPressure, IntakeAir], DefaultSkew,
            "120 * 0.28705 * air flow (g/s) * intake temperature (K) / (rpm * manifold pressure (kPa)). For a four-stroke engine " +
            "this is volumetric efficiency times displacement. The displacement is not known, so compare it only with the same " +
            "engine. Without manifold pressure, barometric pressure * calculated load stands in for it. Rounded to 0.0001."),

        new(PedalThrottleTrackingDelta, "Pedal and throttle difference", Version, "%",
            [RelativePedal, RelativeThrottle], DefaultSkew,
            "Size of relative pedal minus relative throttle position. Without relative throttle, absolute throttle position " +
            "stands in for it. An electronic throttle does not have to follow the pedal. Exact."),

        new(TorqueConverterSlip, "Torque converter slip", Version, "rpm",
            [EngineSpeed, TurbineSpeedSignalId], DefaultSkew,
            "Engine speed minus turbine speed. Only with a level 3 (cross-checked) turbine speed definition. Exact."),
    ];
}
