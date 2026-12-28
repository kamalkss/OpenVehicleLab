using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Rules U1 to U4: is a sensor value believable at all? They need no limit of the car.</summary>
internal static class SensorIntegrityRules
{
    private const string Ambient = "obd.ambient_air_temp";
    private const string OilTemperature = "obd.engine_oil_temp";
    private const int FrozenReadings = 10;
    private const int FrozenSeconds = 60;
    private const decimal ChangedRpm = 300m;
    private const decimal ChangedLoad = 15m;
    private const decimal JumpDegC = 30m;
    private const decimal TopOxygenVolts = 1.275m;
    private static readonly TimeSpan JumpTime = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LongestPause = TimeSpan.FromSeconds(DerivedSignalCatalog.MaxEngineSpeedSilenceSeconds);

    /// <summary>
    /// Raw zero and raw maximum of each scale, where the value itself is not believable. Zero manifold pressure is
    /// impossible, but a turbo engine can reach the top of that scale.
    /// </summary>
    private static readonly (string SignalId, decimal Bottom, decimal? Top, string Unit)[] Ends =
    [
        (DerivedSignalCatalog.Coolant, -40m, 215m, "degC"),
        (DerivedSignalCatalog.IntakeAir, -40m, 215m, "degC"),
        (Ambient, -40m, 215m, "degC"),
        (OilTemperature, -40m, 215m, "degC"),
        (DerivedSignalCatalog.Barometer, 0m, 255m, "kPa"),
        (DerivedSignalCatalog.ManifoldPressure, 0m, null, "kPa"),
    ];

    private static readonly string[] Temperatures = [DerivedSignalCatalog.Coolant, DerivedSignalCatalog.IntakeAir, Ambient, OilTemperature];

    /// <summary>Values that move with the engine. Air temperatures are left out: they are often steady for minutes.</summary>
    private static readonly string[] Moving =
    [
        DerivedSignalCatalog.EngineSpeed, DerivedSignalCatalog.CalculatedLoad, DerivedSignalCatalog.MassAirFlow,
        DerivedSignalCatalog.ManifoldPressure, "obd.timing_advance", "obd.absolute_load", DerivedSignalCatalog.Coolant,
    ];

    private static readonly RuleFindingText EndText = new(
        "Sensor value at the end of its scale",
        ["Open or shorted sensor wiring, or an unplugged connector", "Very cold weather, for a reading of -40 degC", "The car sends this value for a sensor it does not have"],
        ["Compare with the real temperature or pressure", "Look at the connector and wiring of this sensor", "Measure the sensor and its supply with a multimeter"],
        "The standard gives the scale, not a fault limit. Real conditions can reach some ends of a scale.",
        "The lowest or highest value the encoding can hold");

    private static readonly RuleFindingText FrozenText = new(
        "Value does not move while the engine changes",
        ["Sensor or its signal is stuck", "Warm coolant held steady by the thermostat", "Full throttle, where some values stay at their highest", "The car sends a substitute value after a fault"],
        ["Look at the same value on a longer recording from a cold start", "Compare with a related sensor", "Check the sensor connector"],
        "Only equal readings were seen. The value may have moved between them.",
        "Same value in 10 or more readings over 60 s or more, while engine speed changes by 300 rpm or load by 15 %");

    private static readonly RuleFindingText JumpText = new(
        "Temperature changed faster than is possible",
        ["Loose connector or broken wire that opens and closes", "One damaged reply that still looked valid", "The car switched to a substitute value"],
        ["Repeat the recording and move the wiring gently with the engine off", "Clean and check the connector", "Measure the sensor resistance"],
        "One jump can be a single bad reading. Readings more than 2 s apart are not compared.",
        "30 degC or more within 2 s");

    private static readonly RuleFindingText SupportText = new(
        "Car answers a value that it lists as unsupported",
        ["The support list of the car is wrong, which is harmless", "Another module answered under the same name", "The value is a placeholder and means nothing"],
        ["Read the support list again", "Compare the value with another tool"],
        "This does not show a fault of the car. It shows that the value needs checking.",
        "The car's own support list");

    private static readonly RuleFindingText ScaleText = new(
        "Car uses its own scale for some values",
        ["Normal for this car: the standard allows it", "A placeholder reply"],
        ["Treat pressure, air flow and oxygen sensor values as unconfirmed", "Compare one of them with another tool"],
        "The values are shown with the usual scale, so they may be wrong. This is not a fault of the car.",
        "Zero, which means the usual scale");

    public static void EndOfScale(RuleScope scope, RuleOutput output)
    {
        foreach ((string id, decimal bottom, decimal? top, string unit) in Ends)
        {
            if (output.Lacks(scope, id))
            {
                continue;
            }

            IReadOnlyList<DerivedInputReading> readings = scope.Get(id);
            DerivedInputReading[] stuck = [.. readings.Where(r => r.Value <= bottom || r.Value >= top)];
            if (stuck.Length == 0)
            {
                output.Passed();
                continue;
            }

            string values = string.Join(" and ", stuck.Select(static r => r.Value).Distinct().Order().Select(v => $"{Number(v)} {unit}"));
            output.Found(scope, EndText, $"{id} was {values} in {Number(stuck.Length)} of {Number(readings.Count)} readings.",
                stuck.Length == readings.Count ? ByCount(stuck.Length) : DiagnosticFindingConfidence.Low, References(stuck));
        }

        foreach ((byte pid, List<DerivedInputReading> readings) in scope.Live.NarrowSensors)
        {
            string name = $"The oxygen sensor on PID {pid:X2}";
            if (readings.Count < FrozenReadings)
            {
                output.CouldNotJudge(scope, $"{Number(readings.Count)} readings of PID {pid:X2}; {Number(FrozenReadings)} needed", DerivedSignalCatalog.OxygenSensor);
            }
            else if (readings.All(static r => r.Value <= 0m) || readings.All(static r => r.Value >= TopOxygenVolts))
            {
                // A working sensor can read 0 V for a moment, for example while the car slows down without fuel.
                output.Found(scope, EndText, $"{name} was {Number(readings[0].Value)} V in {Number(readings.Count)} of {Number(readings.Count)} readings.",
                    DiagnosticFindingConfidence.Medium, References(readings));
            }
            else
            {
                output.Passed();
            }
        }
    }

    public static void Frozen(RuleScope scope, RuleOutput output)
    {
        bool enough = false;
        foreach (string id in Moving)
        {
            enough |= FrozenSignal(scope, output, id, scope.Get(id));
        }

        foreach ((byte pid, List<DerivedInputReading> readings) in scope.Live.NarrowSensors)
        {
            enough |= FrozenSignal(scope, output, $"The oxygen sensor on PID {pid:X2}", readings);
        }

        if (enough)
        {
            output.Passed();
        }
        else if (Moving.Any(scope.Live.Mentions) || scope.Live.NarrowSensors.Count > 0)
        {
            output.CouldNotJudge(scope, "no value has 10 readings over 60 s without a pause of more than 30 s, together with engine speed or load", Moving);
        }
    }

    public static void ImpossibleJump(RuleScope scope, RuleOutput output)
    {
        foreach (string id in Temperatures)
        {
            if (output.Lacks(scope, id))
            {
                continue;
            }

            IReadOnlyList<DerivedInputReading> readings = scope.Get(id);
            var jumps = new List<(DerivedInputReading Before, DerivedInputReading After)>();
            bool compared = false;
            for (int i = 1; i < readings.Count; i++)
            {
                if (scope.Live.Fits(readings[i - 1].Ticks, readings[i].Ticks, JumpTime))
                {
                    compared = true;
                    if (Math.Abs(readings[i].Value - readings[i - 1].Value) >= JumpDegC)
                    {
                        jumps.Add((readings[i - 1], readings[i]));
                    }
                }
            }

            if (jumps.Count > 0)
            {
                (DerivedInputReading before, DerivedInputReading after) = jumps[0];
                string count = jumps.Count == 1 ? "" : $" {Number(jumps.Count)} jumps like this were seen.";
                output.Found(scope, JumpText,
                    $"{id} went from {Number(before.Value)} to {Number(after.Value)} degC in {Number(scope.Live.Seconds(before.Ticks, after.Ticks))} s.{count}",
                    ByCount(jumps.Count), jumps.SelectMany(static j => new[] { j.Before.Reference, j.After.Reference }));
            }
            else if (compared)
            {
                output.Passed();
            }
            else
            {
                output.CouldNotJudge(scope, $"{id} has no two readings within 2 s", id);
            }
        }
    }

    public static void SupportContradiction(RuleScope scope, RuleOutput output)
    {
        if (scope.SupportConflicts.Count > 0)
        {
            string pids = string.Join(", ", scope.SupportConflicts.Select(static c => c.ParameterId).Distinct().Order().Select(static p => $"{p:X2}"));
            output.Found(scope, SupportText, $"The car answered PID {pids}, but its own list says these are not supported.", DiagnosticFindingConfidence.Medium,
                scope.SupportConflicts.SelectMany(static c => new[] { c.BitmapEvidence!, c.ContradictingEvidence! }));
        }

        var own = scope.ScaleReplies.Where(static r => r.OwnScale).ToList();
        if (own.Count > 0)
        {
            string pids = string.Join(" and ", own.Select(static r => r.Pid).Distinct().Order().Select(static p => $"PID {p:X2}"));
            output.Found(scope, ScaleText, $"{pids} is not zero, so this car sets its own largest values.", DiagnosticFindingConfidence.Medium,
                own.Select(static r => r.Reference));
        }

        if (scope.HasSupportList || scope.ScaleReplies.Count > 0)
        {
            output.Passed();
        }
    }

    /// <summary>Returns true when there was enough data to judge this value.</summary>
    private static bool FrozenSignal(RuleScope scope, RuleOutput output, string name, IReadOnlyList<DerivedInputReading> readings)
    {
        bool isOxygen = name.StartsWith("The oxygen", StringComparison.Ordinal);
        bool isCoolant = name == DerivedSignalCatalog.Coolant;
        bool engineKnown = (name != DerivedSignalCatalog.EngineSpeed && scope.Get(DerivedSignalCatalog.EngineSpeed).Count > 1)
            || (name != DerivedSignalCatalog.CalculatedLoad && scope.Get(DerivedSignalCatalog.CalculatedLoad).Count > 1);
        if (!engineKnown || !Runs(scope, readings, sameValue: false).Any(r => LongEnough(scope, r)))
        {
            return false;
        }

        // Warm coolant is often steady for minutes, so only a recording without any change at all counts.
        // A sensor at the end of its scale is already reported by U1.
        if ((isCoolant && readings.Any(r => r.Value != readings[0].Value))
            || (isOxygen && (readings.All(static r => r.Value <= 0m) || readings.All(static r => r.Value >= TopOxygenVolts))))
        {
            return true;
        }

        foreach (List<DerivedInputReading> run in Runs(scope, readings, sameValue: true).Where(r => LongEnough(scope, r)))
        {
            if (EngineChange(scope, name, run[0].Ticks, run[^1].Ticks) is not { } change)
            {
                continue;
            }

            string unit = isOxygen ? "V" : ObdPidCatalog.All.First(p => p.SignalId == name).Unit;
            output.Found(scope, FrozenText,
                $"{name} stayed at {Number(run[0].Value)} {unit} for {Number(scope.Live.Seconds(run[0].Ticks, run[^1].Ticks))} s " +
                $"({Number(run.Count)} readings), while {change.Words}.",
                isCoolant ? DiagnosticFindingConfidence.Low : DiagnosticFindingConfidence.Medium,
                References(run.Append(change.Lowest).Append(change.Highest)));
            break;
        }

        return true;
    }

    /// <summary>Splits readings where a pause is too long and, if asked, where the value changes.</summary>
    private static IEnumerable<List<DerivedInputReading>> Runs(RuleScope scope, IReadOnlyList<DerivedInputReading> readings, bool sameValue)
    {
        var run = new List<DerivedInputReading>();
        foreach (DerivedInputReading reading in readings)
        {
            if (run.Count > 0 && ((sameValue && run[^1].Value != reading.Value) || !scope.Live.Fits(run[^1].Ticks, reading.Ticks, LongestPause)))
            {
                yield return run;
                run = [];
            }

            run.Add(reading);
        }

        yield return run;
    }

    private static bool LongEnough(RuleScope scope, List<DerivedInputReading> run) =>
        run.Count >= FrozenReadings && scope.Live.Seconds(run[0].Ticks, run[^1].Ticks) >= FrozenSeconds;

    /// <summary>How much the engine changed in this time, or null when it was steady.</summary>
    private static (string Words, DerivedInputReading Lowest, DerivedInputReading Highest)? EngineChange(RuleScope scope, string judged, long from, long to)
    {
        foreach ((string id, decimal needed, string words, string unit) in new[]
        {
            (DerivedSignalCatalog.EngineSpeed, ChangedRpm, "engine speed", "rpm"),
            (DerivedSignalCatalog.CalculatedLoad, ChangedLoad, "load", "%"),
        })
        {
            DerivedInputReading[] during = id == judged ? [] : [.. scope.Get(id).Where(r => r.Ticks >= from && r.Ticks <= to)];
            if (during.Length > 1 && during.MinBy(static r => r.Value) is { } lowest && during.MaxBy(static r => r.Value) is { } highest
                && highest.Value - lowest.Value >= needed)
            {
                return ($"{words} moved between {Number(lowest.Value)} and {Number(highest.Value)} {unit}", lowest, highest);
            }
        }

        return null;
    }
}
