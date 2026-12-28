using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleMath;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>R18: the high-voltage battery, from signals of a vehicle definition of level 2 or higher.</summary>
internal static class HybridBatteryRules
{
    private const string Lowest = "hv.block_voltage_min";
    private const string Highest = "hv.block_voltage_max";
    private const string Volts = "hv.pack_voltage";
    private const string Amps = "hv.pack_current";
    private const string Estimate = "obd.hybrid_battery_remaining_life";
    private const decimal SwingAmps = 10m;
    private const decimal ResistanceSwingAmps = 20m;
    private const int MostSamples = 2000;

    private const string Note = "The car's own battery health figure (PID 5B or a maker's value) is an estimate of the computer, not a measured capacity.";

    private static readonly RuleFindingText ImpossibleText = new(
        "Hybrid battery values contradict each other",
        ["The vehicle definition reads the wrong bytes or scale", "The two values were not read at the same moment", "A battery computer fault"],
        ["Check the definition against a second tool", "Repeat the reading"],
        Note,
        "the lowest block cannot be above the highest");

    private static readonly RuleFindingText FrozenText = new(
        "Hybrid block voltages stay equal while the current changes",
        ["The vehicle definition reads the same bytes twice", "A value the computer does not update"],
        ["Check the definition against a second tool"],
        Note,
        "highest and lowest block equal in every reading while the current moved by 10 A or more");

    private static readonly RuleFindingText SpreadText = new(
        "Hybrid battery blocks differ in voltage",
        ["A weak or unbalanced block", "A connection fault", "The block values were not read at the same moment"],
        ["Repeat under load and at rest", "Compare which block is the lowest each time"],
        Note);

    private static readonly RuleFindingText ResistanceText = new(
        "Hybrid battery internal resistance is high",
        ["An aged battery", "A cold battery", "Voltage and current were not read at the same moment"],
        ["Repeat with a warm battery", "Compare with an earlier recording of this car"],
        Note + " Resistance is |change of voltage / change of current| between readings at low and high current.");

    public static void Evaluate(RuleScope scope, RuleOutput output)
    {
        string[] blocks =
        [
            .. scope.Live.SignalIds.Where(static id => id.StartsWith("hv.block_voltage_", StringComparison.Ordinal) && id is not (Lowest or Highest))
                .Order(StringComparer.Ordinal),
        ];
        bool anyHv = blocks.Length > 0 || scope.Live.SignalIds.Any(static id => id.StartsWith("hv.", StringComparison.Ordinal));
        if (!anyHv)
        {
            if (scope.Live.Mentions(Estimate))
            {
                output.CouldNotJudge(scope, "only the car's own estimate of the hybrid battery was read; no block or pack values", Volts);
            }

            return;
        }

        var ranges = new List<(decimal Low, decimal High, DiagnosticEvidenceReference[] Evidence, long Ticks)>();
        foreach (var (low, high) in Pairs(scope, Lowest, Highest))
        {
            ranges.Add((low.Value, high.Value, [low.Reference, high.Reference], low.Ticks));
        }

        if (blocks.Length > 1)
        {
            foreach (DerivedInputReading first in scope.Get(blocks[0]))
            {
                DerivedInputReading[] together =
                    [first, .. blocks.Skip(1).Select(b => scope.Live.Nearest(b, first.Ticks, Together)).OfType<DerivedInputReading>()];
                if (together.Length == blocks.Length)
                {
                    ranges.Add((together.Min(static r => r.Value), together.Max(static r => r.Value), [.. together.Select(static r => r.Reference)], first.Ticks));
                }
            }
        }

        if (ranges.Count > 0)
        {
            Blocks(scope, output, ranges);
        }

        if (output.Limit("max_hv_internal_resistance") is { } resistance)
        {
            Resistance(scope, output, resistance);
        }
    }

    private static void Blocks(RuleScope scope, RuleOutput output, List<(decimal Low, decimal High, DiagnosticEvidenceReference[] Evidence, long Ticks)> ranges)
    {
        var impossible = ranges.Where(static r => r.Low > r.High).ToList();
        if (impossible.Count > 0)
        {
            output.Found(scope, ImpossibleText,
                $"The lowest block {Number(impossible[0].Low)} V above the highest {Number(impossible[0].High)} V in {Number(impossible.Count)} readings.",
                DiagnosticFindingConfidence.Medium, impossible.SelectMany(static r => r.Evidence));
            return;
        }

        decimal[] current = [.. scope.Get(Amps).Select(static r => r.Value)];
        if (ranges.Count >= RepeatedReadings && current.Length > 1 && current.Max() - current.Min() >= SwingAmps
            && ranges.All(static r => r.Low == r.High))
        {
            output.Found(scope, FrozenText, $"Highest and lowest block were equal in all {Number(ranges.Count)} readings while the current moved.",
                DiagnosticFindingConfidence.Low, ranges.SelectMany(static r => r.Evidence));
            return;
        }

        output.Passed();
        if (output.Limit("max_hv_block_spread") is { } limit)
        {
            var wide = ranges.Where(r => r.High - r.Low > limit.Value).ToList();
            if (wide.Count > 0)
            {
                output.Found(scope, SpreadText,
                    $"Highest and lowest block were up to {Number(wide.Max(static r => r.High - r.Low))} V apart, over the limit in {Number(wide.Count)} of {Number(ranges.Count)} readings.",
                    ByCount(wide.Count), wide.SelectMany(static r => r.Evidence), limit);
            }
        }
    }

    private static void Resistance(RuleScope scope, RuleOutput output, RuleThresholdSpec limit)
    {
        var samples = Pairs(scope, Volts, Amps).Take(MostSamples).ToList();
        var found = new List<(decimal Milliohms, DiagnosticEvidenceReference[] Evidence)>();
        for (int i = 0; i < samples.Count; i++)
        {
            // Within 30 s the charge of the battery has hardly moved.
            for (int j = i + 1; j < samples.Count && scope.Live.Fits(samples[i].First.Ticks, samples[j].First.Ticks, TimeSpan.FromSeconds(30)); j++)
            {
                decimal amps = Math.Abs(samples[j].Second.Value - samples[i].Second.Value);
                if (amps >= ResistanceSwingAmps)
                {
                    found.Add((Math.Abs(samples[j].First.Value - samples[i].First.Value) / amps * 1000m,
                        [.. References([samples[i], samples[j]])]));
                    break;
                }
            }
        }

        if (found.Count == 0)
        {
            output.CouldNotJudge(scope, "no two pack readings within 30 s differed by 20 A or more", Amps);
            return;
        }

        decimal typical = Math.Round(Median(found.Select(static f => f.Milliohms)), 1);
        Over(scope, output, limit, typical, ResistanceText, $"Pack internal resistance was about {Number(typical)} mOhm over {Number(found.Count)} pairs of readings.",
            DiagnosticFindingConfidence.Low, found.SelectMany(static f => f.Evidence));
    }
}
