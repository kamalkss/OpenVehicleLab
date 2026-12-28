using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Wiki;

/// <summary>
/// The built-in guides, written for this project. They copy no repair manual and state no figures of any car: where a
/// figure is needed, the reader is sent to the maker's information for that car.
/// </summary>
public static class DiagnosisWikiCatalog
{
    private const string Disclaimer =
        "OpenVehicleLab general workshop guidance, written for this project. It is not a repair manual of any maker. "
        + "Use the maker's information for your car for figures, procedures and torques.";

    private const string Parked = "Car parked, handbrake on, gearbox in park or neutral, outdoors or with the exhaust led outside.";
    private const string Hot = "Let hot parts cool. Keep hands, hair and clothing clear of belts and fans.";

    public static ImmutableArray<WikiTopic> All { get; } =
    [
        Topic("misfire", WikiTopicKind.FaultGuide, "Misfires: one cylinder or several", "Counted misfires, and how to narrow them down",
            "A cylinder misfires when its charge does not burn properly. The engine computer notices the small drop in crankshaft speed and counts it against that cylinder. "
            + "One cylinder alone points towards something that only that cylinder has. Several cylinders point towards something they share: air, fuel supply, timing or a common electrical feed.",
            ["A rough road or a worn drivetrain can disturb crankshaft speed and look like a misfire.",
             "A vacuum leak near one intake runner can lean out a single cylinder.",
             "On a direct-injection engine, carbon on the intake valves can cause cold-start misfires that fade when warm."],
            ["The count stays with a part when the part is moved to another cylinder.",
             "A mechanical test of that cylinder shows lower sealing than its neighbours.",
             "The count returns under the same conditions after a repair that did not touch the cause."],
            [
                Step("Read and save the codes, the freeze frame and the misfire counters before anything else.", "Clearing or disconnecting the battery throws this evidence away.", null),
                Step("Note whether the count is on one cylinder or spread over several, and whether the engine was cold.", "This decides whether to look at one cylinder or at what they share.", null),
                Step("For one cylinder, swap its ignition coil with a neighbour, then its spark plug, one change at a time.", "If the count follows the part, the part is involved. If it stays, look further.", "Engine off and cool. Ignition off before touching coils."),
                Step("If it does not follow coil or plug, have the injector and the sealing of that cylinder tested.", "Injectors and mechanical faults cannot be judged from the counters alone.", "High-pressure fuel lines on direct-injection engines are for trained people only."),
                Step("On a direct-injection engine with cold-only misfires, have the intake valves looked at with a borescope.", "Fuel does not wash those valves, so deposits can build up.", Hot),
            ],
            ["obd.engine_speed", "obd.calculated_engine_load", "obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.coolant_temp"],
            ["R12", "R16"], null),

        Topic("fuel-trims", WikiTopicKind.FaultGuide, "Fuel trims: vacuum leak or fuel delivery", "Short and long term correction, bank by bank",
            "The engine computer corrects the amount of fuel to reach the mixture it wants. The short term trim reacts at once; the long term trim remembers. "
            + "A positive trim means fuel is being added, so the engine seemed lean. A negative trim means fuel is being taken away. Add both to see the whole correction.",
            ["An exhaust leak before the upstream sensor lets air in and looks like a lean engine.",
             "A tired upstream sensor can push the trims away from where the mixture really is.",
             "A wrong air flow reading shifts the trims even with a tight intake."],
            ["Correction that is large at idle and shrinks as engine speed rises points towards unmetered air.",
             "Correction that grows with load points towards fuel delivery or air metering.",
             "One bank alone points towards that side of the engine; both banks point towards something shared."],
            [
                Step("Warm the engine fully and record the trims at a steady idle.", "Cold engines run on other rules.", Parked),
                Step("Hold a raised, steady engine speed and record again.", "The change between the two is more telling than either alone.", Parked),
                Step("Compare the banks, on an engine that has two.", "It splits the search in half.", null),
                Step("If unmetered air is suspected, have the intake smoke tested.", "It shows a leak without guessing.", "Do not spray flammable liquid around a running engine."),
                Step("If fuel delivery is suspected, record fuel rail pressure under load where the car reports it.", "A falling pressure under load speaks for the supply side.", "Never loosen a fuel line to check pressure."),
            ],
            ["obd.short_term_fuel_trim_bank1", "obd.long_term_fuel_trim_bank1", "obd.short_term_fuel_trim_bank2", "obd.long_term_fuel_trim_bank2",
             "calc.total_fuel_trim_bank1", "calc.total_fuel_trim_bank2", "calc.fuel_trim_bank_delta", "obd.maf_air_flow"],
            ["R6", "R7"], "two-speed-trim"),

        Topic("air-fuel-sensors", WikiTopicKind.SensorGuide, "Wideband air/fuel sensors and narrowband oxygen sensors", "Two kinds of exhaust sensor that read very differently",
            "A narrowband oxygen sensor mainly says whether the exhaust is richer or leaner than the ideal mixture, so its signal switches back and forth. "
            + "A wideband air/fuel sensor says how far from ideal the mixture is, so a steady signal is normal for it. Judging one by the habits of the other leads to wrong conclusions.",
            ["A real mixture fault makes a good sensor read wrong-looking values.",
             "An exhaust leak upstream adds oxygen and reads as lean.",
             "A failed sensor heater keeps a sensor too cold to answer."],
            ["The sensor does not follow a deliberate change of mixture that other values show.",
             "The car's own heater or response self-test is outside its limit."],
            [
                Step("Find out which kind of sensor sits in each position.", "Upstream sensors on many newer cars are wideband; downstream sensors are often narrowband.", null),
                Step("Record the signals while the engine speed is raised briefly and released.", "A working sensor answers the change in mixture.", Parked),
                Step("Read the car's own sensor and heater self-test results.", "The car tests them under conditions you cannot easily repeat.", null),
                Step("Check the exhaust before the sensor for leaks and the connector for damage.", "Both are commoner than a dead sensor.", Hot),
            ],
            ["obd.commanded_air_fuel_equiv_ratio", "obd.short_term_fuel_trim_bank1", "obd.short_term_secondary_o2_trim_bank1", "obd.long_term_secondary_o2_trim_bank1"],
            ["R13", "R15"], "o2-response"),

        Topic("catalyst", WikiTopicKind.MonitorGuide, "Catalytic converter and self-test margins", "What a result close to its limit means",
            "A healthy catalyst stores and releases oxygen, so the downstream sensor stays much calmer than the upstream one. The car scores this in its own self-test and reports the score with its limit. "
            + "A result near the limit is still inside it. It is a reason to watch, not a proof of failure.",
            ["Misfires or a rich mixture overheat and confuse a catalyst.",
             "An exhaust leak near the downstream sensor lowers the score of a good catalyst.",
             "A slow or contaminated oxygen sensor changes what the test sees."],
            ["The result is outside the car's own limit on repeated drives with no misfire, mixture or exhaust fault.",
             "The margin shrinks from one healthy recording to the next."],
            [
                Step("Save the self-test values and their limits.", "A later recording can only show a trend if this one is kept.", null),
                Step("Rule out misfires and fuel trim problems first.", "They can cause the low score and will damage a new catalyst.", null),
                Step("Look for exhaust leaks around both sensors.", "A leak is cheap to find and mimics the fault.", Hot),
                Step("Record again after a normal drive and compare.", "One result under odd conditions proves little.", null),
            ],
            ["obd.catalyst_temp_bank1_sensor1", "obd.catalyst_temp_bank2_sensor1", "obd.catalyst_temp_bank1_sensor2", "obd.catalyst_temp_bank2_sensor2"],
            ["R1", "R2", "R17"], "o2-response"),

        Topic("fuel-rail", WikiTopicKind.SensorGuide, "High-pressure fuel rail on direct injection", "Reading rail pressure without opening anything",
            "On direct injection a pump driven by the engine raises fuel to a very high pressure, and the engine computer sets how much it wants at each moment. "
            + "The pressure is meant to move with load, so a single figure says little. What matters is whether it rises and falls with demand and holds when more fuel is asked.",
            ["A weak low-pressure pump or a blocked filter starves the high-pressure pump.",
             "A rail pressure sensor or its wiring can report a pressure that is not there."],
            ["Pressure falls away under load while the trims go lean.",
             "The car stores a rail pressure code under the same conditions."],
            [
                Step("Record pressure, load and trims together at idle and at a raised engine speed.", "Pressure has no meaning without the demand beside it.", Parked),
                Step("Compare with an earlier recording of the same car.", "Your own car is a better yardstick than a figure from elsewhere.", null),
                Step("Leave any work on the high-pressure side to a trained person with the maker's procedure.", "The pressure can inject fuel through skin and start a fire.", "Never loosen a high-pressure fuel line."),
            ],
            ["obd.fuel_rail_gauge_pressure", "obd.fuel_rail_absolute_pressure", "obd.fuel_rail_pressure_relative", "obd.calculated_engine_load"],
            [], null),

        Topic("airflow", WikiTopicKind.SensorGuide, "Air flow: meter, manifold pressure and barometer", "Three views of the same air",
            "Some engines weigh the incoming air with a flow meter; others work it out from manifold pressure, engine speed and temperature. Some have both. "
            + "With the engine off, the manifold and the barometer are open to the same outside air, so they should agree with each other.",
            ["A leak after the air meter lets in air it never sees.",
             "A dirty air filter or a modified intake changes the readings without a sensor fault.",
             "A warm engine bay makes the intake temperature read higher than the weather."],
            ["Manifold pressure and barometer disagree with the engine off and the key on.",
             "The air flow does not fit engine speed and manifold pressure across several engine speeds."],
            [
                Step("With the engine off after a long stand, record the pressures and temperatures.", "Everything should be at the same outside conditions.", null),
                Step("Record air flow and manifold pressure at idle and at a raised engine speed.", "Both should rise together.", Parked),
                Step("Inspect the intake duct between the air meter and the engine.", "A split or loose clamp is a common cause.", Hot),
                Step("Clean or test a sensor only by the maker's method.", "Air meter elements are easily damaged.", null),
            ],
            ["obd.maf_air_flow", "obd.intake_manifold_abs_pressure", "obd.barometric_pressure", "obd.intake_air_temp", "calc.maf_vs_speed_density_ratio"],
            ["R11", "R21"], "cold-soak-agreement"),

        Topic("throttle-pedal", WikiTopicKind.SensorGuide, "Throttle and accelerator pedal tracking", "What is asked, what moves and what agrees",
            "With an electronic throttle the pedal is a request and the engine computer decides how far the throttle opens. The two need not move alike. "
            + "Pedal and throttle each have two sensors that must agree with one another, which is how the car notices a fault.",
            ["Traction control, cruise control and idle control move the throttle without the pedal.",
             "A floor mat or a stiff pedal changes the request.",
             "Deposits in the throttle body disturb idle without a sensor fault."],
            ["The two pedal or throttle sensors disagree while the movement is slow and smooth.",
             "A reading jumps or drops out when the connector or wiring is moved."],
            [
                Step("With the key on and the engine off, press the pedal slowly from rest to the floor and release.", "Each sensor should move smoothly and return.", "Engine off. Do not do this with the engine running in gear."),
                Step("Look for a jump or a flat spot in the graph.", "It shows a worn track or a poor contact better than any single value.", null),
                Step("Check the pedal movement, the mat and the connectors.", "Mechanical causes are simple to rule out.", "Ignition off before unplugging anything."),
            ],
            ["obd.throttle_position", "obd.relative_throttle_position", "obd.commanded_throttle_actuator",
             "obd.accelerator_pedal_position_d", "obd.accelerator_pedal_position_e", "obd.relative_accelerator_pedal_position", "calc.pedal_throttle_tracking_delta"],
            ["R10"], null),

        Topic("cooling", WikiTopicKind.SystemGuide, "Cooling, warm-up and the thermostat", "How the temperature rises and where it settles",
            "A closed thermostat keeps coolant in the engine so that it warms quickly, then opens to hold the temperature. A thermostat stuck open warms slowly and runs cool; one stuck shut overheats. "
            + "Where a car has a second sensor at the radiator outlet, comparing the two shows when flow through the radiator starts.",
            ["Very cold weather, a long idle or a strong cabin heater slow the warm-up.",
             "A faulty temperature sensor or connector imitates a thermostat fault.",
             "Low coolant or trapped air gives erratic readings."],
            ["The radiator side warms together with the engine from a cold start.",
             "The warm-up stays slow on repeated cold starts in mild weather."],
            [
                Step("Check the coolant level with the engine cold.", "Low coolant explains many odd readings.", "Never open a hot cooling system: it can spray boiling coolant."),
                Step("After a long stand, compare coolant, intake and outside temperature.", "They should be close; a sensor that stands apart is suspect.", null),
                Step("Record a warm-up from cold.", "The shape of the rise shows how the thermostat behaves.", Parked),
                Step("Stop at once if the temperature keeps rising past its usual place.", "Overheating damages the engine.", "Switch the engine off and let it cool."),
            ],
            ["obd.coolant_temp", "obd.coolant_temp_sensor1", "obd.coolant_temp_sensor2", "obd.intake_air_temp", "obd.ambient_air_temp", "calc.coolant_warmup_rate"],
            ["R4", "R5", "R20"], "warm-up"),

        Topic("charging", WikiTopicKind.SystemGuide, "Battery, alternator and supply voltage drop", "What the adapter sees against what a module sees",
            "With the engine off, the voltage of the low-voltage system reflects its battery. With the engine running it reflects the charging system, which many cars vary on purpose. "
            + "The adapter measures at the diagnostic socket and a module measures at its own pins, so a difference between them can point to a loss in wiring, a fuse or an earth.",
            ["Smart charging lowers the voltage on purpose at times.",
             "Heavy electrical use or a very cold battery changes the reading.",
             "The adapter and the module each have their own measuring error."],
            ["A voltage difference that grows when electrical load is switched on.",
             "A charging voltage that does not rise at all after the engine starts.",
             "A battery test by a proper tester under load."],
            [
                Step("Record the voltage with the key on before starting.", "It is the starting point for everything after.", null),
                Step("Record again at idle, then with lights and rear window heater on.", "A charging system should hold up under load.", Parked),
                Step("Compare the adapter voltage with the module voltage.", "A clear difference sends you to the wiring first.", null),
                Step("Inspect battery terminals and earth straps, and have the battery tested.", "A poor connection is commoner than a failed alternator.", "Remove metal jewellery. Do not short the battery terminals."),
            ],
            ["obd.control_module_voltage", "obd.engine_speed", "calc.charging_voltage_delta", "calc.supply_voltage_drop"],
            ["R8"], "charging"),

        Topic("evap", WikiTopicKind.SystemGuide, "Fuel vapour purge and idle vacuum", "When the car draws stored vapour into the engine",
            "Fuel vapour from the tank is stored in a canister and drawn into the engine through a purge valve. While purging, the mixture changes and the trims move. "
            + "A purge valve that leaks when it should be shut acts like a small vacuum leak.",
            ["A loose or damaged fuel filler cap sets leak codes without any purge fault.",
             "Ordinary purge events move idle pressure and trims for a while."],
            ["Trims or idle pressure move although the car commands no purge.",
             "A smoke test or the car's own leak test finds the leak."],
            [
                Step("Check the filler cap and its seal.", "It is the commonest and cheapest cause.", "Engine off, no open flame."),
                Step("Record idle pressure, commanded purge and trims together at a warm idle.", "It shows whether changes follow the command.", Parked),
                Step("Have the system smoke tested if a leak is suspected.", "A leak cannot be located from the data alone.", "No ignition sources near fuel vapour."),
            ],
            ["obd.commanded_evap_purge", "obd.evap_vapor_pressure", "obd.intake_manifold_abs_pressure", "obd.short_term_fuel_trim_bank1"],
            [], "evap-idle-stability"),

        Topic("hybrid", WikiTopicKind.SystemGuide, "Hybrid and electric battery: block spread and resistance", "What can be worked out, against the car's own health figure",
            "A high-voltage pack is made of blocks. Blocks that drift apart under load suggest that some are weaker. The pack's internal resistance can be estimated from how its voltage moves when the current changes. "
            + "The car's own state of health figure is an estimate of its own, made by rules the maker does not publish. The two need not agree.",
            ["A cold or nearly empty pack shows a larger spread.",
             "Blocks balancing after a long stand or a charge change the picture.",
             "Readings taken at different moments make a false difference."],
            ["The same block stands apart under load on repeated readings.",
             "Estimated resistance rises between recordings made at a similar temperature and charge."],
            [
                Step("Record with the car ready, first with little electrical use and then with much.", "Weak blocks show under load.", Parked),
                Step("Compare the spread and the estimate with earlier recordings.", "A trend means more than one value.", null),
                Step("Leave the high-voltage pack and its wiring to a qualified person.", "The pack can kill.", "Never open the pack or touch orange high-voltage cables."),
            ],
            ["obd.hybrid_battery_remaining_life", "obd.control_module_voltage"],
            ["R18"], "hybrid-hv-load"),

        Topic("diesel", WikiTopicKind.SystemGuide, "Diesel particle filter, exhaust temperatures and EGR", "Whether the numbers make sense together",
            "A particle filter traps soot and burns it off from time to time, which raises the exhaust temperatures for a while. Exhaust recirculation feeds some exhaust back into the intake. "
            + "Temperatures along the exhaust, the requested recirculation and its error should fit what the engine is doing.",
            ["A regeneration in progress raises temperatures on purpose.",
             "Short trips stop regeneration from finishing and load the filter.",
             "A failed temperature sensor imitates a hot or cold section."],
            ["A temperature that stays out of step with its neighbours in all conditions.",
             "A recirculation error that stays large at a steady warm idle."],
            [
                Step("Record the exhaust temperatures with the engine cold.", "Cold sensors should read close to the outside air.", null),
                Step("Record again warm and note whether a regeneration is running.", "It changes what is ordinary.", "The exhaust can be extremely hot during regeneration. Keep away from dry grass and fuel."),
                Step("Follow the maker's procedure for filter and EGR work.", "Forced regeneration and cleaning can do harm if done wrong.", "Do not remove or disable emissions equipment."),
            ],
            ["obd.egt_bank1_sensor1", "obd.dpf_temp_bank1_inlet", "obd.dpf_temp_bank1_outlet", "obd.commanded_egr", "obd.egr_error"],
            ["R19"], null),

        Topic("bus-health", WikiTopicKind.SystemGuide, "Modules on the network and faults that spread", "One fault can raise codes in several modules",
            "Modules share information over the car's network. When one module has a problem, others that depend on it may store codes of their own. "
            + "For example, a Toyota or Lexus brake or stability module may store C1201 only to say that the engine module reported a fault. A lost-communication code names a silence, not its cause.",
            ["A low or unstable supply voltage makes modules drop out and store many codes.",
             "A recording only hears the modules it asked. A module not listed is unknown, not fine."],
            ["The same module stays silent while others answer the same questions.",
             "The secondary code goes away and stays away after the first cause is repaired."],
            [
                Step("Save the codes of every module before anything is cleared.", "Which module saw what, and when, is the evidence.", null),
                Step("Rule out low battery voltage first.", "It explains many codes at once.", null),
                Step("Start with the engine or source module when another module only passes a fault on.", "Chasing the secondary code wastes parts.", null),
                Step("For a silent module, check its fuse, earth and connectors by the maker's wiring information.", "Power and wiring fail more often than modules.", "Never probe airbag wiring."),
            ],
            ["obd.control_module_voltage"], [], null),

        Topic("freeze-frame", WikiTopicKind.MonitorGuide, "Freeze frames and stored snapshots", "The moment a code was stored",
            "When the engine computer stores a fault code it may keep a snapshot of values from that moment. Some cars keep several snapshots, or extra records per code. "
            + "They tell under which conditions the fault was seen. They are not what the car is doing now.",
            ["A snapshot belongs to one code; reading it as the cause of another misleads.",
             "Some modules replace an old snapshot with a newer one."],
            ["The fault returns when the car is brought back to the same conditions.",
             "Several snapshots share the same temperature, speed or load."],
            [
                Step("Save the snapshot before clearing any code.", "Clearing erases it.", null),
                Step("Note temperature, speed and load in it.", "They say how to reproduce the fault.", null),
                Step("Compare it with a live recording under similar conditions.", "The difference shows what has changed.", "One person drives and another reads. Never read the screen while driving."),
            ],
            ["obd.coolant_temp", "obd.engine_speed", "obd.vehicle_speed", "obd.calculated_engine_load"], ["R3b"], null),

        Topic("baselines", WikiTopicKind.MonitorGuide, "Healthy baselines and faults that have been there for years", "Comparing a car with itself",
            "Recordings made while a car had no known fault give a yardstick for that car. A later value outside the earlier spread is a change, not yet a fault. "
            + "A car with a long-standing fault has no healthy past, so its baseline would hide the fault. The car's own limits and cited limits help there.",
            ["Different weather, temperature, load or fuel explain many differences.",
             "Too few healthy recordings make the spread look narrower than it is."],
            ["The same value stays outside the earlier spread under matching conditions.",
             "A self-test of the car agrees with the change."],
            [
                Step("Mark a recording as healthy only when the car had no known fault.", "A wrong mark spoils the yardstick.", null),
                Step("Record under similar conditions each time.", "Only like can be compared with like.", null),
                Step("For an old fault, use the car's own limits and cited limits instead of your own past readings.", "Your past readings already contain the fault.", null),
            ],
            [], ["R2"], null),

        Topic("data-origin", WikiTopicKind.SensorGuide, "Where a value comes from", "Measured, calculated or estimated",
            "A diagnostic value may be measured by a sensor, smoothed, calculated or estimated by the engine computer, or be only what the computer is asking for. "
            + "A commanded value does not show that anything moved. An estimated value can look steady and plausible while the real part behaves differently.",
            ["A substitute value used during a sensor fault looks like a normal reading.",
             "Values read at different moments can seem to contradict each other."],
            ["A measured value and an independent measurement agree.",
             "A commanded change is followed by a change in a measured value."],
            [
                Step("Check the origin label before relying on a value.", "It says how much the value can prove.", null),
                Step("Confirm an estimate with a measured value where one exists.", "An estimate cannot test itself.", null),
                Step("Measure with a meter when a decision depends on it.", "The car can only report what it believes.", "Use a meter only on circuits you know are safe to probe."),
            ],
            ["obd.calculated_engine_load", "obd.commanded_throttle_actuator", "obd.coolant_temp"], [], null),
    ];

    /// <summary>Null when no guide has this id.</summary>
    public static WikiTopic? Find(string topicId) => All.FirstOrDefault(t => t.TopicId == topicId);

    private static WikiCheckStep Step(string action, string why, string? safety) => new(0, action, why, safety);

    private static WikiTopic Topic(
        string id, WikiTopicKind kind, string title, string subtitle, string physics, string[] mimics, string[] proves,
        WikiCheckStep[] steps, string[] signals, string[] rules, string? guidedTest) =>
        new(id, kind, title, subtitle, physics, [.. mimics], [.. proves],
            [.. steps.Select(static (step, i) => step with { StepNumber = i + 1 })],
            [.. signals], [.. rules], guidedTest, Disclaimer);
}
