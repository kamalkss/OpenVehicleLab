using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleMath;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>R19 exhaust and particle filter temperatures, R20 two coolant sensors, R21 pressures with the engine off.</summary>
internal static class DieselAndThermalRules
{
    private const string Sensor1 = "obd.coolant_temp_sensor1";
    private const string Sensor2 = "obd.coolant_temp_sensor2";
    private const string Manifold = "obd.intake_manifold_abs_pressure";
    private const string Barometer = "obd.barometric_pressure";
    private const string PlaceNote = "Where the second sensor sits differs per car. This rule assumes it is at the radiator outlet.";

    private static readonly RuleFindingText ExhaustText = new(
        "Exhaust temperatures of the two banks differ",
        ["An injector, air or exhaust fault on one bank", "An exhaust temperature sensor", "The banks were not under the same load"],
        ["Repeat at a steady load", "Compare fuel trim or injector values of the two banks"],
        "Median of readings of the same sensor position taken within 2 s of each other.");

    private static readonly RuleFindingText FilterText = new(
        "Particle filter hotter than the limit",
        ["A regeneration that runs too hot", "Extra fuel reaching the exhaust", "A temperature sensor fault"],
        ["Stop the engine only after it has cooled at idle", "Read the fault codes"],
        "A regeneration makes the filter hot on purpose.");

    private static readonly RuleFindingText InversionText = new(
        "Second coolant sensor warmer than the first while warming",
        ["The sensors are not where this rule assumes", "A coolant sensor or its wiring"],
        ["Repeat from a cold start", "Compare both sensors with the engine cold after a night"],
        PlaceNote,
        "sensor 2 above sensor 1 for at least 3 readings and 30 s while sensor 1 is below 75 degC");

    private static readonly RuleFindingText LockstepText = new(
        "Both coolant sensors warm together from cold",
        ["A thermostat stuck open", "The second sensor sits in the engine block on this car"],
        ["Feel when the upper radiator hose gets warm", "Look up where the second sensor sits"],
        PlaceNote,
        "sensor 2 rose with sensor 1, within 3 degC, over a rise of 20 degC or more below 75 degC");

    private static readonly RuleFindingText ApartText = new(
        "The two coolant sensors differ widely when warm",
        ["Normal for a radiator outlet sensor at speed or in cold weather", "A coolant sensor or thermostat fault"],
        ["Repeat at a warm idle", "Check the coolant level with the engine cold"],
        PlaceNote);

    private static readonly RuleFindingText PressureText = new(
        "Manifold pressure and barometer disagree with the engine off",
        ["The pressure sensor or its wiring", "The engine had only just stopped", "A blocked pressure port"],
        ["Repeat after the car has stood", "Compare with the local air pressure"],
        "With the engine off both should read the air around the car.");

    public static void Exhaust(RuleScope scope, RuleOutput output)
    {
        if (output.Limit("max_egt_bank_delta") is { } spread
            && (scope.Live.SignalIds.Any(static id => id.StartsWith("obd.egt_", StringComparison.Ordinal))))
        {
            bool compared = false;
            for (int n = 1; n <= 4; n++)
            {
                var pairs = Pairs(scope, $"obd.egt_bank1_sensor{n}", $"obd.egt_bank2_sensor{n}");
                if (pairs.Count < RepeatedReadings)
                {
                    continue;
                }

                compared = true;
                decimal apart = Median(pairs.Select(static p => Math.Abs(p.First.Value - p.Second.Value)));
                Over(scope, output, spread, apart, ExhaustText, $"Exhaust sensor {Number(n)} of the two banks was a median {Number(apart)} degC apart.",
                    DiagnosticFindingConfidence.Medium, References(pairs));
            }

            if (!compared)
            {
                output.CouldNotJudge(scope, "the same exhaust sensor was not read often enough on both banks", "obd.egt_bank2_sensor1");
            }
        }

        if (output.Limit("max_dpf_temp") is { } highest)
        {
            DerivedInputReading[] readings =
                [.. scope.Live.SignalIds.Where(static id => id.StartsWith("obd.dpf_temp_", StringComparison.Ordinal)).Order(StringComparer.Ordinal).SelectMany(scope.Get)];
            if (readings.Length > 0)
            {
                DerivedInputReading[] over = [.. readings.Where(r => r.Value > highest.Value)];
                Over(scope, output, highest, readings.Max(static r => r.Value), FilterText,
                    $"Particle filter temperature reached {Number(readings.Max(static r => r.Value))} degC.",
                    ByCount(over.Length), over.Select(static r => r.Reference));
            }
        }
    }

    public static void TwoCoolantSensors(RuleScope scope, RuleOutput output)
    {
        if (output.Lacks(scope, Sensor1, Sensor2))
        {
            return;
        }

        var pairs = Pairs(scope, Sensor1, Sensor2);
        var warming = pairs.Where(static p => p.First.Value < 75m).ToList();
        if (warming.Count >= RepeatedReadings && warming[0].First.Value < 50m
            && !scope.Live.Fits(warming[0].First.Ticks, warming[^1].First.Ticks, TimeSpan.FromSeconds(29)))
        {
            List<(DerivedInputReading First, DerivedInputReading Second)> run = [], inverted = [];
            foreach (var pair in warming)
            {
                run = pair.Second.Value > pair.First.Value ? run : [];
                if (pair.Second.Value > pair.First.Value)
                {
                    run.Add(pair);
                }

                if (run.Count >= RepeatedReadings && !scope.Live.Fits(run[0].First.Ticks, run[^1].First.Ticks, TimeSpan.FromSeconds(29)))
                {
                    inverted = run;
                }
            }

            (decimal first, decimal second) = (warming[0].First.Value, warming[0].Second.Value);
            if (inverted.Count > 0)
            {
                output.Found(scope, InversionText, $"Coolant sensor 2 above sensor 1 in {Number(inverted.Count)} readings in a row while warming.",
                    DiagnosticFindingConfidence.Low, References(inverted));
            }
            else if (warming[^1].First.Value - first >= 20m
                && warming.All(p => Math.Abs((p.Second.Value - second) - (p.First.Value - first)) <= 3m))
            {
                output.Found(scope, LockstepText,
                    $"Both coolant sensors rose together by about {Number(warming[^1].First.Value - first)} degC from cold.",
                    DiagnosticFindingConfidence.Low, References(warming));
            }
            else
            {
                output.Passed();
            }
        }

        if (output.Limit("max_dual_coolant_delta") is { } limit)
        {
            var warm = pairs.Where(static p => p.First.Value >= DerivedSignalCatalog.WarmCoolantDegC).ToList();
            if (warm.Count >= RepeatedReadings)
            {
                decimal apart = Median(warm.Select(static p => Math.Abs(p.First.Value - p.Second.Value)));
                Over(scope, output, limit, apart, ApartText, $"The two coolant sensors were a median {Number(apart)} degC apart with a warm engine.",
                    DiagnosticFindingConfidence.Medium, References(warm));
            }
        }
    }

    public static void PressureWithEngineOff(RuleScope scope, RuleOutput output)
    {
        if (output.Limit("max_key_on_map_baro_delta") is not { } limit
            || output.Lacks(scope, DerivedSignalCatalog.EngineSpeed, Manifold, Barometer))
        {
            return;
        }

        var stopped = new List<(decimal Apart, DiagnosticEvidenceReference[] Evidence)>();
        foreach (var (manifold, air) in Pairs(scope, Manifold, Barometer))
        {
            if (scope.Live.Nearest(DerivedSignalCatalog.EngineSpeed, manifold.Ticks, Together) is { Value: 0m } speed)
            {
                stopped.Add((Math.Abs(manifold.Value - air.Value), [manifold.Reference, air.Reference, speed.Reference]));
            }
        }

        if (stopped.Count == 0)
        {
            output.CouldNotJudge(scope, "manifold and barometric pressure were not both read with the engine off", DerivedSignalCatalog.EngineSpeed);
            return;
        }

        decimal typical = Median(stopped.Select(static s => s.Apart));
        Over(scope, output, limit, typical, PressureText, $"With the engine off, manifold and barometric pressure were {Number(typical)} kPa apart.",
            ByCount(stopped.Count), stopped.SelectMany(static s => s.Evidence));
    }
}
