using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// The versioned rules, in the order they run. Rules U1 to U4, R1, R2, R3, R3b, R12 and R16, and parts of R17, R18 and R20,
/// judge by the car's own limits, the SAE J1979 encoding or plain physics. The rest stay off until the caller supplies cited limits.
/// </summary>
public static class ProductionRuleCatalog
{
    private const string Version = "1.0.0";
    private const string Standard = "SAE J1979";
    private const string CarLimit = "The car's own limits (SAE J1979 Service 06)";
    private const string Cited = "Supplied by the caller with a source and a citation";

    internal const string StoredCodes = "obd.stored_codes";
    internal const string LampStatus = "obd.monitor_status";
    internal const string SelfTests = "obd.monitor_test_results";
    internal const string FreezeFrame = "obd.freeze_frame";
    internal const string SupportList = "obd.supported_pids";
    internal const string WheelSpeeds = "broadcast.wheel_speeds";

    public static ImmutableArray<DiagnosticRuleMetadata> All { get; } =
    [
        Open("U1", "Sensor at the end of its scale", Standard + " scale limits", "obd.coolant_temp", "obd.intake_air_temp", "obd.ambient_air_temp",
            "obd.engine_oil_temp", "obd.barometric_pressure", "obd.intake_manifold_abs_pressure", "ovl.obd.o2_afr"),
        Open("U2", "Value frozen while the engine changes (R9)", "Fixed counts and times of this rule", "obd.engine_speed", "obd.calculated_engine_load"),
        Open("U3", "Temperature jumps faster than it can change", "Fixed step and time of this rule", "obd.coolant_temp", "obd.intake_air_temp"),
        Open("U4", "The car contradicts its own support list or scale", Standard, SupportList),
        Open("R1", "Self-test outside the car's own limit", CarLimit, SelfTests),
        Open("R2", "Self-test moving towards its limit", CarLimit, SelfTests),
        Open("R3", "Warning lamp or code count disagrees with the code list", Standard, LampStatus, StoredCodes),
        Open("R3b", "Conditions when the code was stored, against now", "No limit: a comparison of facts", FreezeFrame, StoredCodes),
        Gated("R4", "Temperatures disagree before the engine starts", ["obd.engine_speed", "obd.coolant_temp", "obd.intake_air_temp"],
            Limit("max_cold_soak_difference", "degC")),
        Gated("R5", "Engine warms too slowly or gets too hot", ["obd.coolant_temp", "calc.coolant_warmup_rate"],
            Limit("min_warmup_rate", "degC/min"), Limit("max_coolant_temperature", "degC")),
        Gated("R6", "Fuel trim differs between idle and 2,500 rpm", ["calc.total_fuel_trim_bank1", "calc.total_fuel_trim_bank2"],
            Limit("max_trim_change", "%")),
        Gated("R7", "Fuel trim differs between the banks", ["calc.fuel_trim_bank_delta"], Limit("max_bank_difference", "%")),
        Gated("R8", "Supply voltage with the engine running", ["obd.control_module_voltage", "obd.engine_speed"],
            Limit("min_running_voltage", "V"), Limit("max_running_voltage", "V"), Limit("max_voltage_spread", "V"), Limit("max_supply_drop", "V")),
        Gated("R10", "Pedal and throttle, or the two pedal sensors, disagree", ["calc.pedal_throttle_tracking_delta"],
            Limit("max_pedal_throttle_difference", "%"), Limit("max_pedal_sensor_difference", "%")),
        Gated("R11", "Air flow does not fit engine speed and pressure", ["calc.maf_vs_speed_density_ratio"],
            Limit("min_air_flow_index", "L"), Limit("max_air_flow_index", "L")),
        Open("R12", "Misfires counted by the car", CarLimit + "; any count above zero is shown", SelfTests),
        Gated("R13", "Oxygen sensor behaviour", ["calc.o2_upstream_switching_rate", "calc.o2_downstream_variance"],
            Limit("min_switching_rate", "Hz"), Limit("max_downstream_spread", "V")),
        Gated("R14", "One wheel speed differs from the other three", [WheelSpeeds], Limit("max_wheel_difference", "km/h", "%")),
        Gated("R15", "Wideband air/fuel sensor behaviour", ["ovl.obd.o2_afr", "obd.commanded_air_fuel_equiv_ratio"],
            Limit("max_lambda_tracking_error", "lambda"), Limit("min_wideband_response_span", "lambda")),
        Open("R16", "Pattern of the counted misfires", CarLimit + "; a pattern, not a cause", SelfTests),
        Hybrid("R17", "Catalyst margin and temperature of the two banks", [SelfTests], Limit("max_catalyst_bank_temp_delta", "degC")),
        Hybrid("R18", "Hybrid battery block spread and internal resistance", ["obd.hybrid_battery_remaining_life", "hv.pack_voltage"],
            Limit("max_hv_block_spread", "V"), Limit("max_hv_internal_resistance", "mOhm")),
        Gated("R19", "Exhaust and particle filter temperatures", ["obd.egt_bank1_sensor1", "obd.dpf_temp_bank1_inlet"],
            Limit("max_egt_bank_delta", "degC"), Limit("max_dpf_temp", "degC")),
        Hybrid("R20", "Two coolant sensors and warm-up", ["obd.coolant_temp_sensor1", "obd.coolant_temp_sensor2"],
            Limit("max_dual_coolant_delta", "degC")),
        Gated("R21", "Manifold pressure and barometer with the engine off",
            ["obd.engine_speed", "obd.intake_manifold_abs_pressure", "obd.barometric_pressure"], Limit("max_key_on_map_baro_delta", "kPa")),
    ];

    private static DiagnosticRuleMetadata Open(string id, string name, string source, params string[] signals) =>
        new(id, Version, name, RequiresCitedThresholds: false, source, [.. signals], []);

    private static DiagnosticRuleMetadata Gated(string id, string name, ImmutableArray<string> signals, params RuleThresholdRequirement[] thresholds) =>
        new(id, Version, name, RequiresCitedThresholds: true, Cited, signals, [.. thresholds]);

    /// <summary>A part that always runs, and further checks that each need their cited limit.</summary>
    private static DiagnosticRuleMetadata Hybrid(string id, string name, ImmutableArray<string> signals, params RuleThresholdRequirement[] thresholds) =>
        new(id, Version, name, RequiresCitedThresholds: false, "Physics and the car's own limits; further checks need a cited limit", signals, [.. thresholds]);

    private static RuleThresholdRequirement Limit(string name, params string[] units) => new(name, [.. units]);
}
