using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.GuidedTests;

/// <summary>
/// The tests that ship with the app. The speeds and temperatures here only say when a test is being done. They are not
/// limits for the car, and no result is judged against them.
/// </summary>
public static class GuidedTestCatalog
{
    private const string Rpm = "obd.engine_speed";
    private const string Coolant = "obd.coolant_temp";

    private const string Voltage = "obd.control_module_voltage";
    private const string FuelTrim1 = "obd.short_term_fuel_trim_bank1";
    private const string Manifold = "obd.intake_manifold_abs_pressure";
    private const string Hybrid = "obd.hybrid_battery_remaining_life";

    private static readonly GuidedRange Idle = new(Rpm, 400, 1200);
    private static readonly GuidedRange Fast = new(Rpm, 2200, 2800);
    private static readonly GuidedRange Stopped = new(Rpm, 0, 0);
    private static readonly GuidedRange Warm = new(Coolant, 70, 130);
    private const string NotWarm = "The engine was not warm. Drive until the temperature gauge is in its usual place, park, and do the test again.";
    private const string WasRunning = "The engine was running. Do this test with the ignition on and the engine off.";

    public static ImmutableArray<GuidedTest> All { get; } =
    [
        new(
            "warm-up", "Warm-up from cold",
            "Shows how the coolant warms up at idle. Start it soon after starting a cold engine.",
            [new GuidedStep("Idle", "Leave the engine idling. Do not touch the pedals. Watch the temperature gauge.", TimeSpan.FromMinutes(9), null, TimeSpan.Zero, false)],
            [Coolant, Rpm],
            Coolant,
            new GuidedRange(Coolant, -40, 50),
            "The engine was already warm. Do this test after the car has stood for some hours.",
            80),
        new(
            "two-speed-trim", "Fuel trim at two speeds",
            "Shows how much the engine computer corrects the fuel, at idle and at about 2,500 rpm. Do it with a warm engine.",
            [
                new GuidedStep("Idle", "Leave the engine idling. Do not touch the pedals.", TimeSpan.FromSeconds(60), Idle, TimeSpan.FromSeconds(10), false),
                new GuidedStep(
                    "About 2,500 rpm", "Sit in the driver's seat with your foot on the brake. Hold the accelerator so that the engine turns at about 2,500 rpm.",
                    TimeSpan.FromSeconds(60), new GuidedRange(Rpm, 2200, 2800), TimeSpan.FromSeconds(10), false),
            ],
            [
                Rpm, Coolant, "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2",
                "obd.long_term_fuel_trim_bank2", "obd.maf_air_flow", "obd.calculated_engine_load",
            ],
            "obd.short_term_fuel_trim_bank1",
            new GuidedRange(Coolant, 70, 130),
            "The engine was not warm. Drive until the temperature gauge is in its usual place, park, and do the test again.",
            null),
        new(
            "charging", "Charging",
            "Shows the voltage with little and with much electricity in use.",
            [
                Charging("Nothing extra on", "Switch off the lights, the heated rear window and the fan."),
                Charging("Lights and heated window on", "Switch on the headlights, the heated rear window and the fan."),
                Charging("Off again", "Switch off the headlights, the heated rear window and the fan."),
            ],
            ["obd.control_module_voltage", Rpm],
            "obd.control_module_voltage",
            null,
            null,
            null),
        new(
            "cold-soak-agreement", "Cold-soak sensor check",
            "Shows the temperature and pressure sensors side by side before the engine starts. Do it after the car has stood for some hours.",
            [new GuidedStep("Key on, engine off", "Ignition on, engine off. Do not start it.", TimeSpan.FromSeconds(30), Stopped, TimeSpan.Zero, false)],
            [
                Rpm, Coolant, "obd.coolant_temp_sensor1", "obd.intake_air_temp", "obd.ambient_air_temp", Manifold, "obd.barometric_pressure",
            ],
            Coolant,
            Stopped,
            WasRunning,
            null)
        { StartsWithEngineOff = true },
        new(
            "o2-response", "Oxygen and A/F sensor snap-throttle",
            "Records how the fuel correction answers a short rise in engine speed. Do it with a warm engine.",
            [
                new GuidedStep("Idle", "Leave the engine idling.", TimeSpan.FromSeconds(30), Idle, TimeSpan.FromSeconds(5), false),
                new GuidedStep("Short rise", "With your foot on the brake, bring the engine briefly to about 2,500 rpm.",
                    TimeSpan.FromSeconds(5), Fast, TimeSpan.Zero, false),
                new GuidedStep("Idle again", "Release the accelerator and leave the engine idling.", TimeSpan.FromSeconds(30), Idle, TimeSpan.Zero, false),
            ],
            [Rpm, Coolant, "obd.commanded_air_fuel_equiv_ratio", FuelTrim1, "obd.short_term_fuel_trim_bank2"],
            FuelTrim1,
            Warm,
            NotWarm,
            null),
        new(
            "evap-idle-stability", "Idle vacuum and EVAP purge stability",
            "Records the manifold pressure and the fuel vapour purge at a warm idle.",
            [new GuidedStep("Idle", "Leave the engine idling. Do not touch the pedals.", TimeSpan.FromSeconds(90), Idle, TimeSpan.FromSeconds(10), false)],
            [Rpm, Coolant, Manifold, "obd.maf_air_flow", "obd.commanded_evap_purge", "obd.evap_vapor_pressure", FuelTrim1],
            Manifold,
            Warm,
            NotWarm,
            null),
        new(
            "hybrid-hv-load", "Hybrid battery load check",
            "For a hybrid in Ready mode. Records the car's own battery figure with little and with much electricity in use.",
            [
                new GuidedStep("Little load", "Car in Ready mode, climate, headlights and rear defogger off.",
                    TimeSpan.FromSeconds(45), null, TimeSpan.FromSeconds(10), false),
                new GuidedStep("Much load", "Switch on the climate control, headlights and rear defogger. Then press 'I did it'.",
                    TimeSpan.FromSeconds(45), null, TimeSpan.FromSeconds(10), true),
                new GuidedStep("Off again", "Switch them off again. Then press 'I did it'.",
                    TimeSpan.FromSeconds(45), null, TimeSpan.FromSeconds(10), true),
            ],
            [Hybrid, Voltage, Rpm],
            Hybrid,
            null,
            null,
            null),
        new(
            "cranking-recovery", "Battery and alternator recovery",
            "Records the voltage before the engine starts and while it idles afterwards.",
            [
                new GuidedStep("Key on, engine off", "Ignition on, engine off.", TimeSpan.FromSeconds(10), Stopped, TimeSpan.Zero, false),
                new GuidedStep("Start and idle", "Start the engine and leave it idling. Then press 'I did it'.",
                    TimeSpan.FromSeconds(60), Idle, TimeSpan.Zero, true),
            ],
            [Voltage, Rpm],
            Voltage,
            Stopped,
            WasRunning,
            null)
        { StartsWithEngineOff = true },
    ];

    private static GuidedStep Charging(string name, string instruction) =>
        new(name, instruction + " Then press 'I did it'.", TimeSpan.FromSeconds(45), Idle, TimeSpan.FromSeconds(10), true);
}
