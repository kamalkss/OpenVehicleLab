using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Rule R14: three wheels agree and the fourth does not.</summary>
internal static class WheelSpeedRule
{
    private static readonly TimeSpan Together = TimeSpan.FromSeconds(0.1);
    private static readonly WheelPosition[] Positions = Enum.GetValues<WheelPosition>();

    private static readonly RuleFindingText Text = new(
        "One wheel speed differs from the other three",
        ["Different tyre size, wear or pressure", "A tight bend or a spinning wheel", "Wheel speed sensor, its ring or its wiring"],
        ["Check tyre size and pressure", "Repeat on a straight road at a steady speed", "Clean the sensor and check its connector"],
        "Reported only after three moments in a row. The meaning of the broadcast must be cross-checked first.");

    public static void Evaluate(RuleInputs inputs, ImmutableArray<WheelSpeedSample> samples, RuleOutput output)
    {
        RuleThresholdSpec limit = output.Limit("max_wheel_difference")!;
        ImmutableArray<WheelSpeedSample> confirmed = [.. samples.Where(static s => s.EvidenceLevel == 3 && !string.IsNullOrWhiteSpace(s.SourceName))];
        if (confirmed.IsEmpty && !samples.IsEmpty)
        {
            output.CouldNotJudge(null, "wheel speeds need a named module and level 3 (cross-checked)", ProductionRuleCatalog.WheelSpeeds);
        }

        foreach (var group in confirmed.GroupBy(static s => (Source: s.SourceName.Trim(), s.ClockSegmentId)).OrderBy(static g => g.Key))
        {
            if (!inputs.TryGetClock(group.Key.ClockSegmentId, out Time.ClockSegment? clock))
            {
                output.CouldNotJudge(null, "wheel speeds have no usable time", ProductionRuleCatalog.WheelSpeeds);
                continue;
            }

            var wheels = new DerivedSignalScope(group.Key.Source, clock!);
            foreach (WheelSpeedSample sample in group)
            {
                wheels.Add(sample.Wheel.ToString(), new(sample.TimestampTicks, sample.KilometresPerHour, sample.EvidenceReference));
            }

            wheels.SortByTime();
            EvaluateModule(new RuleScope(wheels), limit, output);
        }
    }

    private static void EvaluateModule(RuleScope scope, RuleThresholdSpec limit, RuleOutput output)
    {
        int moments = 0;
        WheelPosition? odd = null;
        List<DerivedInputReading> run = [];
        (WheelPosition Wheel, List<DerivedInputReading> Readings)? worst = null;
        foreach (DerivedInputReading anchor in scope.Get(nameof(WheelPosition.FrontLeft)))
        {
            DerivedInputReading[] four = [.. Positions.Select(p => scope.Live.Nearest(p.ToString(), anchor.Ticks, Together)).OfType<DerivedInputReading>()];
            if (four.Length < Positions.Length || !scope.Live.Fits(four.Min(static r => r.Ticks), four.Max(static r => r.Ticks), Together))
            {
                continue;
            }

            moments++;
            WheelPosition? now = OddOne(four, limit);
            run = now is not null && now == odd ? run : [];
            odd = now;
            if (now is { } wheel)
            {
                run.AddRange(four);
                worst = worst is null || run.Count > worst.Value.Readings.Count ? (wheel, run) : worst;
            }
        }

        if (moments < RepeatedReadings)
        {
            output.CouldNotJudge(scope, $"all four wheels were read within 0.1 s at {Number(moments)} moments; {Number(RepeatedReadings)} needed", ProductionRuleCatalog.WheelSpeeds);
        }
        else if (worst is { } found && found.Readings.Count >= RepeatedReadings * Positions.Length)
        {
            string speeds = string.Join(", ", Positions.Select(p => $"{p} {Number(found.Readings[(int)p - 1].Value)}"));
            output.Found(scope, Text, $"{found.Wheel} differed from the other three at {Number(found.Readings.Count / Positions.Length)} moments in a row. First: {speeds} km/h.",
                DiagnosticFindingConfidence.Medium, References(found.Readings), limit);
        }
        else
        {
            output.Passed();
        }
    }

    private static WheelPosition? OddOne(DerivedInputReading[] four, RuleThresholdSpec limit)
    {
        for (int i = 0; i < four.Length; i++)
        {
            decimal[] others = [.. four.Where((_, index) => index != i).Select(static r => r.Value)];
            decimal allowed = limit.Unit == "%" ? others.Sum() / others.Length * limit.Value / 100m : limit.Value;
            bool othersAgree = others.Max() - others.Min() <= allowed;
            if (othersAgree && allowed > 0m && others.All(o => Math.Abs(four[i].Value - o) > allowed))
            {
                return Positions[i];
            }
        }

        return null;
    }
}
