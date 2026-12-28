using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// Rules R4 to R8, R10, R11 and R13. Each compares values with a limit that the caller must supply with its source. A value
/// exactly at the limit is accepted.
/// </summary>
internal static class EngineRules
{
    private const string Ambient = "obd.ambient_air_temp";
    private const string PedalD = "obd.accelerator_pedal_position_d";
    private const string PedalE = "obd.accelerator_pedal_position_e";
    private const string ReadAgain = "Repeat the recording under the same conditions";
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(2);

    private static readonly RuleFindingText SoakText = new(
        "Temperatures disagree before the engine starts",
        ["The engine was used recently and is still warm", "Sun on the car, or an engine heater", "One temperature sensor reads wrong"],
        ["Repeat after a night parked in the shade", "Compare with an ordinary thermometer", "Measure the sensor that differs"],
        "Engine off was confirmed. How long the car was parked is not known.");

    private static readonly RuleFindingText SlowText = new(
        "Engine warms up slowly",
        ["Cold weather, a long idle or a strong cabin heater", "Thermostat stuck open", "Coolant sensor reads too low"],
        ["Repeat on a normal drive from cold", "Check the coolant level with the engine cold", "Feel when the upper radiator hose gets warm"],
        "Outside temperature and engine load are not taken into account.");

    private static readonly RuleFindingText HotText = new(
        "Coolant got hotter than the limit",
        ["Low coolant", "Fan, thermostat or water pump problem", "Coolant sensor or its wiring"],
        ["Stop driving and let the engine cool", "Check the coolant level only when it is cold", "Watch if the fan starts"],
        "A single reading can be wrong.");

    private static readonly RuleFindingText SpeedText = new(
        "Fuel correction differs between idle and 2,500 rpm",
        ["Air leak, which matters most at idle", "Air flow sensor or fuel pressure, which matter most at higher speed", "Exhaust leak before the oxygen sensor"],
        ["Repeat the two-speed test with a warm engine", "Look and listen for air leaks", "Compare air flow and fuel pressure with the repair manual"],
        "Median of the warm closed-loop readings at each speed.");

    private static readonly RuleFindingText BankText = new(
        "The two banks need different fuel correction",
        ["Air or exhaust leak on one side", "Oxygen sensor on one side", "Injector on one side"],
        ["Repeat with a warm engine", "Look for leaks on the side with the higher correction", "Compare the oxygen sensors of both banks"],
        "Median of the warm closed-loop readings.");

    private static readonly RuleFindingText VoltageText = new(
        "Supply voltage outside the limit with the engine running",
        ["Normal smart charging", "Battery being charged after a start", "Alternator, belt, ground or cable problem", "Adapter measures wrongly"],
        ["Measure at the battery with a multimeter, engine running", "Check battery terminals and ground cable", "Repeat with lights and fan on"],
        "Measured at the engine module, not at the battery.");

    private static readonly RuleFindingText PedalText = new(
        "Pedal and throttle values do not match",
        ["The two values were not read at the same moment", "Normal control: the car may move the throttle on its own", "Pedal sensor, throttle or wiring"],
        ["Hold the pedal still at several positions with the engine off and read again", "Check the connectors"],
        "Reported only after three readings in a row, because a fast movement also makes them differ.");

    private static readonly RuleFindingText AirText = new(
        "Air flow does not fit engine speed and pressure",
        ["Air leak after the air flow sensor", "Dirty air flow sensor", "Blocked air filter or exhaust", "Pressure or intake temperature sensor", "The limit is for another engine"],
        [ReadAgain, "Check the air filter and hoses", "Compare air flow with the repair manual"],
        "Median of all readings. Assumes a four-stroke engine.");

    private static readonly RuleFindingText SwitchText = new(
        "Front oxygen sensor switches slowly",
        ["Old or contaminated sensor", "Exhaust leak near the sensor", "Mixture held rich or lean by another fault", "This engine controls in a different way"],
        [ReadAgain + " at 2,500 rpm with a warm engine", "Check fuel trim on the same bank", "Look for exhaust leaks"],
        "Each full cycle has two crossings. Valid only for narrow-range sensors.");

    private static readonly RuleFindingText RearText = new(
        "Rear oxygen sensor moves more than expected",
        ["Catalytic converter stores less oxygen", "Exhaust leak near the rear sensor", "Changing engine load during the recording"],
        ["Read the car's own catalyst self-test", "Repeat at a steady speed", "Look for exhaust leaks"],
        "The spread is highest minus lowest voltage, so one unusual reading is enough.");

    public static void ColdSoak(RuleScope scope, RuleOutput output)
    {
        if (output.Lacks(scope, DerivedSignalCatalog.EngineSpeed, DerivedSignalCatalog.Coolant, DerivedSignalCatalog.IntakeAir))
        {
            return;
        }

        DerivedInputReading? started = scope.Get(DerivedSignalCatalog.EngineSpeed).FirstOrDefault(static r => r.Value > 0m);
        var before = new List<(string Id, DerivedInputReading Reading, DerivedInputReading Off)>();
        foreach (string id in new[] { DerivedSignalCatalog.Coolant, DerivedSignalCatalog.IntakeAir, Ambient })
        {
            foreach (DerivedInputReading reading in scope.Get(id).Where(r => started is null || r.Ticks < started.Ticks))
            {
                if (scope.Live.Nearest(DerivedSignalCatalog.EngineSpeed, reading.Ticks, Together) is { Value: 0m } off)
                {
                    before.Add((id, reading, off));
                    break;
                }
            }
        }

        if (before.Count(static b => b.Id != Ambient) < 2)
        {
            output.CouldNotJudge(scope, "coolant and intake temperature were not both read with the engine off, before the first start", DerivedSignalCatalog.EngineSpeed);
            return;
        }

        var highest = before.MaxBy(static b => b.Reading.Value);
        var lowest = before.MinBy(static b => b.Reading.Value);
        Above(scope, output, "max_cold_soak_difference", highest.Reading.Value - lowest.Reading.Value, SoakText,
            v => $"{highest.Id} was {Number(highest.Reading.Value)} degC and {lowest.Id} was {Number(lowest.Reading.Value)} degC, {v} degC apart.",
            DiagnosticFindingConfidence.Low, References(before.SelectMany(static b => new[] { b.Reading, b.Off })));
    }

    public static void WarmUp(RuleScope scope, RuleOutput output)
    {
        IReadOnlyList<DerivedInputReading> coolant = scope.Get(DerivedSignalCatalog.Coolant);
        if (output.Lacks(scope, DerivedSignalCatalog.Coolant))
        {
            return;
        }

        if (output.Limit("max_coolant_temperature") is { } hottest)
        {
            DerivedInputReading[] over = [.. coolant.Where(r => r.Value > hottest.Value)];
            decimal top = coolant.Max(static r => r.Value);
            Above(scope, output, hottest.ThresholdName, top, HotText, v => $"{DerivedSignalCatalog.Coolant} reached {v} degC, over the limit in {Number(over.Length)} readings.",
                ByCount(over.Length), References(over));
        }

        if (output.Limit("min_warmup_rate") is null)
        {
            return;
        }

        foreach (DerivedSignalSample rate in Assessed(scope, output, DerivedSignalCatalog.CoolantWarmupRate))
        {
            // The first two references are the first and last coolant reading. Once the engine is hot the rate falls to
            // zero, which is normal, so only an engine that never got hot is judged.
            long from = rate.InputEvidenceReferences[0].TimestampTicks!.Value;
            long to = rate.InputEvidenceReferences[1].TimestampTicks!.Value;
            DerivedInputReading[] during = [.. coolant.Where(r => r.Ticks >= from && r.Ticks <= to)];
            if (during[0].Value >= DerivedSignalCatalog.WarmCoolantDegC)
            {
                output.CouldNotJudge(scope, "the engine was already at 70 degC or more when it started", DerivedSignalCatalog.CoolantWarmupRate);
            }
            else if (during.Any(static r => r.Value >= DerivedSignalCatalog.WarmCoolantDegC))
            {
                output.Passed();
            }
            else
            {
                Below(scope, output, "min_warmup_rate", rate.Value!.Value, SlowText,
                    v => $"Coolant rose {v} degC/min over {Number(scope.Live.Seconds(from, to))} s and did not reach 70 degC.",
                    ByCount(during.Length), rate.InputEvidenceReferences);
            }
        }
    }

    public static void TrimAtTwoSpeeds(RuleScope scope, RuleOutput output)
    {
        foreach ((string id, string bank) in new[] { (DerivedSignalCatalog.TotalFuelTrimBank1, "Bank 1"), (DerivedSignalCatalog.TotalFuelTrimBank2, "Bank 2") })
        {
            var idle = new List<(decimal Value, DiagnosticEvidenceReference[] Evidence)>();
            var fast = new List<(decimal Value, DiagnosticEvidenceReference[] Evidence)>();
            DerivedSignalSample[] samples = Assessed(scope, output, id);
            foreach (DerivedSignalSample sample in samples)
            {
                if (WarmClosedLoop(scope, sample.TimestampTicks!.Value) is not { } warm
                    || scope.Live.Nearest(DerivedSignalCatalog.EngineSpeed, sample.TimestampTicks.Value, Together) is not { } speed)
                {
                    continue;
                }

                List<(decimal, DiagnosticEvidenceReference[])>? band = speed.Value is >= DerivedSignalCatalog.RunningRpm and <= DerivedSignalCatalog.IdleTopRpm ? idle
                    : speed.Value is >= DerivedSignalCatalog.FastLowestRpm and <= DerivedSignalCatalog.FastHighestRpm ? fast : null;
                band?.Add((sample.Value!.Value, [.. sample.InputEvidenceReferences, speed.Reference, .. warm]));
            }

            if (samples.Length == 0)
            {
                continue;
            }

            if (idle.Count < RepeatedReadings || fast.Count < RepeatedReadings)
            {
                output.CouldNotJudge(scope, $"{bank} has {Number(idle.Count)} warm closed-loop readings at idle and {Number(fast.Count)} near 2,500 rpm; 3 of each needed", id);
                continue;
            }

            decimal atIdle = Median(idle.Select(static r => r.Value));
            decimal atSpeed = Median(fast.Select(static r => r.Value));
            Above(scope, output, "max_trim_change", Math.Abs(atIdle - atSpeed), SpeedText,
                v => $"{bank} total fuel trim was {Number(atIdle)} % at idle and {Number(atSpeed)} % near 2,500 rpm, {v} % apart.",
                DiagnosticFindingConfidence.Medium, idle.Concat(fast).SelectMany(static r => r.Evidence));
        }
    }

    public static void BankImbalance(RuleScope scope, RuleOutput output)
    {
        DerivedSignalSample[] samples = Assessed(scope, output, DerivedSignalCatalog.FuelTrimBankDelta);
        var warm = new List<(decimal Value, DiagnosticEvidenceReference[] Evidence)>();
        foreach (DerivedSignalSample sample in samples)
        {
            if (WarmClosedLoop(scope, sample.TimestampTicks!.Value) is { } conditions)
            {
                warm.Add((sample.Value!.Value, [.. sample.InputEvidenceReferences, .. conditions]));
            }
        }

        if (samples.Length > 0 && warm.Count < RepeatedReadings)
        {
            output.CouldNotJudge(scope, $"{Number(warm.Count)} warm closed-loop readings of both banks; 3 needed", DerivedSignalCatalog.FuelTrimBankDelta);
        }
        else if (warm.Count > 0)
        {
            Above(scope, output, "max_bank_difference", Median(warm.Select(static r => r.Value)), BankText,
                v => $"Total fuel trim of the two banks was {v} % apart over {Number(warm.Count)} readings.",
                DiagnosticFindingConfidence.Medium, warm.SelectMany(static r => r.Evidence));
        }
    }

    public static void SupplyVoltage(RuleScope scope, RuleOutput output)
    {
        if (output.Limit("max_supply_drop") is { } drop)
        {
            DerivedSignalSample[] drops = Assessed(scope, output, DerivedSignalCatalog.SupplyVoltageDrop);
            DerivedSignalSample[] over = [.. drops.Where(s => s.Value > drop.Value)];
            if (drops.Length > 0)
            {
                Above(scope, output, drop.ThresholdName, drops.Max(static s => s.Value!.Value), VoltageText,
                    v => $"The adapter measured up to {v} V more than the engine module.", ByCount(over.Length), over.SelectMany(static s => s.InputEvidenceReferences));
            }
        }

        RuleThresholdSpec? low = output.Limit("min_running_voltage");
        RuleThresholdSpec? high = output.Limit("max_running_voltage");
        RuleThresholdSpec? spread = output.Limit("max_voltage_spread");
        if ((low ?? high) is not null && !output.Lacks(scope, DerivedSignalCatalog.ModuleVoltage, DerivedSignalCatalog.EngineSpeed))
        {
            var running = new List<(DerivedInputReading Volts, DerivedInputReading Speed)>();
            foreach (DerivedInputReading volts in scope.Get(DerivedSignalCatalog.ModuleVoltage))
            {
                if (scope.Live.Nearest(DerivedSignalCatalog.EngineSpeed, volts.Ticks, Together) is { Value: >= DerivedSignalCatalog.RunningRpm } speed)
                {
                    running.Add((volts, speed));
                }
            }

            if (running.Count == 0)
            {
                output.CouldNotJudge(scope, "no module voltage was read within 2 s of an engine speed of 400 rpm or more", DerivedSignalCatalog.ModuleVoltage);
                return;
            }

            foreach (RuleThresholdSpec limit in new[] { low, high }.OfType<RuleThresholdSpec>())
            {
                bool lowest = ReferenceEquals(limit, low);
                var outside = running.Where(r => lowest ? r.Volts.Value < limit.Value : r.Volts.Value > limit.Value).ToList();
                decimal extreme = lowest ? running.Min(static r => r.Volts.Value) : running.Max(static r => r.Volts.Value);
                Judge(scope, output, limit, outside.Count > 0, VoltageText,
                    $"{DerivedSignalCatalog.ModuleVoltage} {(lowest ? "fell to" : "rose to")} {Number(extreme)} V with the engine running, outside the limit in {Number(outside.Count)} of {Number(running.Count)} readings.",
                    ByCount(outside.Count), References(outside.SelectMany(static r => new[] { r.Volts, r.Speed })));
            }
        }

        if (spread is not null)
        {
            foreach (DerivedSignalSample sample in Assessed(scope, output, DerivedSignalCatalog.ChargingVoltageDelta))
            {
                Above(scope, output, spread.ThresholdName, sample.Value!.Value, VoltageText,
                    v => $"Module voltage moved over a range of {v} V with the engine running.", DiagnosticFindingConfidence.Low, sample.InputEvidenceReferences);
            }
        }
    }

    public static void PedalAndThrottle(RuleScope scope, RuleOutput output)
    {
        if (output.Limit("max_pedal_throttle_difference") is { } tracking)
        {
            DerivedSignalSample[] all = Assessed(scope, output, DerivedSignalCatalog.PedalThrottleTrackingDelta);
            DerivedSignalSample[] relative = [.. all.Where(static s => s.Subject == DerivedSignalCatalog.RelativeThrottleSubject)];
            if (all.Length > 0 && relative.Length == 0)
            {
                // A closed throttle does not read 0 % on the absolute scale, so the difference would never be zero.
                output.CouldNotJudge(scope, "only the absolute throttle position was read, which has a different zero", DerivedSignalCatalog.RelativeThrottle);
            }
            else if (all.Length > 0)
            {
                InARow(scope, output, tracking, relative.Select(static s => (s.Value!.Value, s.InputEvidenceReferences.ToArray())).ToList(), "Pedal and throttle");
            }
        }

        if (output.Limit("max_pedal_sensor_difference") is { } sensors && !output.Lacks(scope, PedalD, PedalE))
        {
            var pairs = new List<(decimal, DiagnosticEvidenceReference[])>();
            foreach (DerivedInputReading first in scope.Get(PedalD))
            {
                if (scope.Live.Nearest(PedalE, first.Ticks, Together) is { } second)
                {
                    pairs.Add((Math.Abs(first.Value - second.Value), [first.Reference, second.Reference]));
                }
            }

            InARow(scope, output, sensors, pairs, $"{PedalD} and {PedalE}");
        }
    }

    public static void AirFlow(RuleScope scope, RuleOutput output)
    {
        DerivedSignalSample[] all = Assessed(scope, output, DerivedSignalCatalog.MafVsSpeedDensityRatio);
        DerivedSignalSample[] usable = [.. all.Where(static s => s.Subject == DerivedSignalCatalog.ManifoldSubject)];
        if (all.Length == 0)
        {
            return;
        }

        if (usable.Length < RepeatedReadings)
        {
            // Many cars calculate load from the air flow sensor, so such a value would check the sensor against itself.
            output.CouldNotJudge(scope, usable.Length == 0
                ? $"the values come from {DerivedSignalCatalog.LoadSubject}, which can hide a faulty air flow sensor; manifold pressure is needed"
                : $"{Number(usable.Length)} readings; {Number(RepeatedReadings)} needed", DerivedSignalCatalog.ManifoldPressure);
            return;
        }

        decimal median = Median(usable.Select(static s => s.Value!.Value));
        var evidence = usable.SelectMany(static s => s.InputEvidenceReferences);
        Below(scope, output, "min_air_flow_index", median, AirText, v => $"The air flow value was {v} L, below the band, over {Number(usable.Length)} readings.", DiagnosticFindingConfidence.Medium, evidence);
        Above(scope, output, "max_air_flow_index", median, AirText, v => $"The air flow value was {v} L, above the band, over {Number(usable.Length)} readings.", DiagnosticFindingConfidence.Medium, evidence);
    }

    public static void OxygenSensors(RuleScope scope, RuleOutput output)
    {
        if (output.Limit("min_switching_rate") is not null)
        {
            foreach (DerivedSignalSample sample in Assessed(scope, output, DerivedSignalCatalog.O2UpstreamSwitchingRate))
            {
                if (WarmClosedLoopThroughout(scope, sample) is { } conditions)
                {
                    Below(scope, output, "min_switching_rate", sample.Value!.Value, SwitchText, v => $"The sensor on {sample.Subject} crossed 0.45 V at {v} Hz.",
                        DiagnosticFindingConfidence.Medium, sample.InputEvidenceReferences.Concat(conditions));
                }
                else
                {
                    output.CouldNotJudge(scope, $"a warm engine in closed loop was not confirmed at the start and end of the readings on {sample.Subject}", DerivedSignalCatalog.O2UpstreamSwitchingRate);
                }
            }
        }

        if (output.Limit("max_downstream_spread") is not null)
        {
            foreach (DerivedSignalSample sample in Assessed(scope, output, DerivedSignalCatalog.O2DownstreamVariance))
            {
                Above(scope, output, "max_downstream_spread", sample.Value!.Value, RearText, v => $"The sensor on {sample.Subject} moved over a range of {v} V in warm closed loop.",
                    DiagnosticFindingConfidence.Medium, sample.InputEvidenceReferences);
            }
        }
    }

    /// <summary>The calculated values of this scope. When there is none, the reason becomes a note.</summary>
    private static DerivedSignalSample[] Assessed(RuleScope scope, RuleOutput output, string signalId)
    {
        DerivedSignalSample[] own = [.. scope.Derived.Where(s => s.SignalId == signalId)];
        foreach (DerivedSignalSample sample in own.Where(static s => !s.IsAssessed))
        {
            output.CouldNotJudge(scope, $"{signalId}: {sample.NotAssessedReason}", signalId);
        }

        return [.. own.Where(static s => s.IsAssessed)];
    }

    internal static DiagnosticEvidenceReference[]? WarmClosedLoop(RuleScope scope, long ticks) =>
        scope.Live.Nearest(DerivedSignalCatalog.Coolant, ticks, Together) is { Value: >= DerivedSignalCatalog.WarmCoolantDegC } coolant
        && scope.Live.Nearest(DerivedSignalCatalog.FuelSystem, ticks, Together) is { Value: 1m } loop
            ? [coolant.Reference, loop.Reference]
            : null;

    private static DiagnosticEvidenceReference[]? WarmClosedLoopThroughout(RuleScope scope, DerivedSignalSample sample)
    {
        // The reply that says where the sensors are is evidence too, but it can come from any time.
        long[] times = [.. sample.InputEvidenceReferences
            .Where(static r => !IsSensorList(r.RawHex)).Select(static r => r.TimestampTicks!.Value)];
        (long from, long to) = (times.Min(), times.Max());
        return WarmClosedLoop(scope, from) is { } start && WarmClosedLoop(scope, to) is { } end
            && scope.Get(DerivedSignalCatalog.FuelSystem).Where(r => r.Ticks >= from && r.Ticks <= to).All(static r => r.Value == 1m)
                ? [.. start, .. end]
                : null;
    }

    private static bool IsSensorList(string rawHex) =>
        OfflineDiagnosticInvestigator.TryDecodeHex(rawHex, out byte[] reply, out _) && reply is [0x41, 0x13 or 0x1D, ..];

    private static void InARow(
        RuleScope scope,
        RuleOutput output,
        RuleThresholdSpec limit,
        List<(decimal Difference, DiagnosticEvidenceReference[] Evidence)> readings,
        string what)
    {
        if (readings.Count < RepeatedReadings)
        {
            output.CouldNotJudge(scope, $"{what}: {Number(readings.Count)} readings; {Number(RepeatedReadings)} needed", limit.ThresholdName);
            return;
        }

        List<(decimal Difference, DiagnosticEvidenceReference[] Evidence)> best = [];
        List<(decimal Difference, DiagnosticEvidenceReference[] Evidence)> run = [];
        foreach (var reading in readings)
        {
            run = reading.Difference > limit.Value ? run : [];
            if (reading.Difference > limit.Value)
            {
                run.Add(reading);
            }

            best = run.Count > best.Count ? run : best;
        }

        Judge(scope, output, limit, best.Count >= RepeatedReadings, PedalText,
            $"{what} were up to {Number(best.Count == 0 ? 0m : best.Max(static r => r.Difference))} % apart in {Number(best.Count)} readings in a row.",
            DiagnosticFindingConfidence.Medium, best.SelectMany(static r => r.Evidence));
    }

    private static void Above(RuleScope scope, RuleOutput output, string limitName, decimal value, RuleFindingText text, Func<string, string> words,
        DiagnosticFindingConfidence confidence, IEnumerable<DiagnosticEvidenceReference> evidence)
    {
        if (output.Limit(limitName) is { } limit)
        {
            Judge(scope, output, limit, value > limit.Value, text, words(Number(value)), confidence, evidence);
        }
    }

    private static void Below(RuleScope scope, RuleOutput output, string limitName, decimal value, RuleFindingText text, Func<string, string> words,
        DiagnosticFindingConfidence confidence, IEnumerable<DiagnosticEvidenceReference> evidence)
    {
        if (output.Limit(limitName) is { } limit)
        {
            Judge(scope, output, limit, value < limit.Value, text, words(Number(value)), confidence, evidence);
        }
    }

    private static void Judge(RuleScope scope, RuleOutput output, RuleThresholdSpec limit, bool outside, RuleFindingText text, string summary,
        DiagnosticFindingConfidence confidence, IEnumerable<DiagnosticEvidenceReference> evidence)
    {
        if (outside)
        {
            output.Found(scope, text, summary, confidence, evidence, limit);
        }
        else
        {
            output.Passed();
        }
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
