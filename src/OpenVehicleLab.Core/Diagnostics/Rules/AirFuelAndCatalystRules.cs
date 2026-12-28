using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleMath;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>R15 wideband sensors, R16 the pattern of counted misfires, R17 the catalyst.</summary>
internal static class AirFuelAndCatalystRules
{
    private const string Commanded = "obd.commanded_air_fuel_equiv_ratio";
    private const byte FirstCylinderMonitor = 0xA2;
    private const byte LastCylinderMonitor = 0xAD;

    private static readonly RuleFindingText TrackingText = new(
        "Air/fuel sensor does not read what the computer asks for",
        ["An air or exhaust leak, or a fuelling fault that the computer cannot correct", "The sensor or its wiring", "The two values were not read at the same moment"],
        ["Repeat warm at a steady idle", "Look for exhaust leaks before the sensor", "Compare the fuel trim of the same bank"],
        "Median of the warm closed-loop readings, compared as equivalence ratio.");

    private static readonly RuleFindingText SpanText = new(
        "Air/fuel sensor barely moved while the request did",
        ["A slow or stuck sensor", "The readings were too far apart to catch the movement"],
        ["Repeat with the snap-throttle guided test", "Read fewer values so this one is read more often"],
        "Judged only when the commanded ratio itself moved by at least the limit.");

    private static readonly RuleFindingText SingleText = new(
        "Misfires mostly on one cylinder",
        ["Spark plug or coil of that cylinder", "Injector of that cylinder", "An air leak or low compression at that cylinder"],
        ["Swap the coil or plug with another cylinder and see whether the count moves", "Check compression of that cylinder"],
        "The car's own counters. The pattern says where to look first, not what is wrong.",
        "at least 75 % of the counted misfires on one cylinder, and at least 5");

    private static readonly RuleFindingText ManyText = new(
        "Misfires on several cylinders",
        ["An air leak, or low fuel pressure", "Valve timing", "Deposits on the intake valves of a direct-injection engine", "Several worn spark plugs"],
        ["Note which of these cylinders share a bank", "Read fuel trim and fuel pressure", "Look for intake leaks"],
        "The car's own counters. Which cylinders share a bank differs per engine, and is not known here.",
        "misfires counted on more than one cylinder");

    private static readonly RuleFindingText MarginText = new(
        "Catalyst test close to the car's own limit",
        ["An ageing catalytic converter", "An exhaust leak or an oxygen sensor fault", "A drive that did not suit the test"],
        ["Read the self-tests again after a longer drive", "Check for exhaust leaks"],
        "The test still passes. This only says how little is left.",
        "less than 5 % of the car's own range left");

    private static readonly RuleFindingText BankHeatText = new(
        "The two catalytic converters differ in temperature",
        ["Misfire or rich running on the hotter side", "A catalytic converter or temperature sensor fault", "The banks were not under the same condition"],
        ["Compare the misfire counts and fuel trim of the two banks", "Repeat at a steady speed"],
        "Median of readings taken within 2 s of each other.");

    public static void Wideband(RuleScope scope, RuleOutput output)
    {
        if (!scope.Live.HasWidebandSensor)
        {
            return;
        }

        if (scope.Live.UpstreamWideSensors.Count == 0)
        {
            output.CouldNotJudge(scope, "no wideband sensor before the catalytic converter was read from this ECU", "ovl.obd.o2_afr");
            return;
        }

        if (output.Lacks(scope, Commanded))
        {
            return;
        }

        foreach ((byte pid, IReadOnlyList<DerivedInputReading> readings) in scope.Live.UpstreamWideSensors)
        {
            var warm = new List<(DerivedInputReading Sensor, DerivedInputReading Asked, DiagnosticEvidenceReference[] Evidence)>();
            foreach (DerivedInputReading sensor in readings)
            {
                if (scope.Live.Nearest(Commanded, sensor.Ticks, Together) is { } asked
                    && EngineRules.WarmClosedLoop(scope, sensor.Ticks) is { } conditions)
                {
                    warm.Add((sensor, asked, [sensor.Reference, asked.Reference, .. conditions]));
                }
            }

            if (warm.Count < RepeatedReadings)
            {
                output.CouldNotJudge(scope, $"PID {pid:X2}: {Number(warm.Count)} warm closed-loop readings; {Number(RepeatedReadings)} needed", "ovl.obd.o2_afr");
                continue;
            }

            if (output.Limit("max_lambda_tracking_error") is { } tracking)
            {
                decimal off = Median(warm.Select(static r => Math.Abs(r.Sensor.Value - r.Asked.Value)));
                decimal shown = Math.Round(off, 3);
                Over(scope, output, tracking, off, TrackingText,
                    $"Upstream wideband sensor PID {pid:X2} was a median {Number(shown)} from the commanded equivalence ratio over {Number(warm.Count)} warm closed-loop readings.",
                    DiagnosticFindingConfidence.Medium, warm.SelectMany(static r => r.Evidence));
            }

            if (output.Limit("min_wideband_response_span") is { } span)
            {
                decimal asked = warm.Max(static r => r.Asked.Value) - warm.Min(static r => r.Asked.Value);
                decimal moved = warm.Max(static r => r.Sensor.Value) - warm.Min(static r => r.Sensor.Value);
                if (asked < span.Value)
                {
                    output.CouldNotJudge(scope, $"PID {pid:X2}: the commanded ratio moved too little to judge the sensor's response", Commanded);
                }
                else if (moved < span.Value)
                {
                    output.Found(scope, SpanText,
                        $"Commanded ratio moved by {Number(Math.Round(asked, 3))} while upstream wideband sensor PID {pid:X2} moved only {Number(Math.Round(moved, 3))}.",
                        DiagnosticFindingConfidence.Low, warm.SelectMany(static r => r.Evidence), span);
                }
                else
                {
                    output.Passed();
                }
            }
        }
    }

    public static void MisfirePattern(RuleScope scope, RuleOutput output)
    {
        ObdMonitorTestResult[] counters = [.. scope.SelfTests.Where(static r =>
            r is { MonitorId: >= FirstCylinderMonitor and <= LastCylinderMonitor, TestId: 0x0B or 0x0C, UnitAndScalingId: 0x24 })];
        if (counters.Length == 0)
        {
            return;
        }

        ObdMonitorTestResult[] ran = [.. counters.Where(static r => !ObdSelfTestText.HasNotRun(r))];
        if (ran.Length == 0)
        {
            output.CouldNotJudge(scope, "the misfire counters have not run: their values and limits are all zero", ProductionRuleCatalog.SelfTests);
            return;
        }

        ObdMonitorTestResult[] latest =
        [
            .. ran.GroupBy(static r => (r.TestId, r.MonitorId)).OrderBy(static g => g.Key)
                .Select(static g => g.OrderBy(static r => r.EvidenceReference!.TimestampTicks!.Value).Last()),
        ];
        // The counts of this or the last drive when they show anything, otherwise the average of the last ten drives.
        byte test = latest.Any(static r => r.TestId == 0x0C && r.RawTestValue > 0) ? (byte)0x0C : (byte)0x0B;
        ObdMonitorTestResult[] counts = [.. latest.Where(r => r.TestId == test)];
        ObdMonitorTestResult[] misfiring = [.. counts.Where(static r => r.RawTestValue > 0)];
        int total = misfiring.Sum(static r => r.RawTestValue);
        if (total == 0)
        {
            output.Passed();
            return;
        }

        if (counts.Length < 2)
        {
            output.CouldNotJudge(scope, "only one cylinder's counter was read, so there is no pattern", ProductionRuleCatalog.SelfTests);
            return;
        }

        ObdMonitorTestResult top = misfiring.MaxBy(static r => r.RawTestValue)!;
        string span = test == 0x0C ? "this or the last drive" : "the average of the last ten drives";
        IEnumerable<DiagnosticEvidenceReference> evidence = counts.Select(static r => r.EvidenceReference!);
        if (top.RawTestValue >= 5 && top.RawTestValue * 4L >= total * 3L)
        {
            output.Found(scope, SingleText,
                $"Cylinder {Number(top.MonitorId - FirstCylinderMonitor + 1)} holds {Number(top.RawTestValue)} of {Number(total)} counted misfires ({span}).",
                DiagnosticFindingConfidence.Low, evidence);
        }
        else if (misfiring.Length > 1)
        {
            string each = string.Join(", ", misfiring.Select(static r => $"cylinder {Number(r.MonitorId - FirstCylinderMonitor + 1)}: {Number(r.RawTestValue)}"));
            output.Found(scope, ManyText, $"Misfires are counted on {Number(misfiring.Length)} cylinders ({span}): {each}.",
                DiagnosticFindingConfidence.Low, evidence);
        }
        else
        {
            output.Passed();
        }
    }

    public static void Catalyst(RuleScope scope, RuleOutput output)
    {
        foreach (ObdMonitorTestResult result in scope.SelfTests
            .Where(static r => r.MonitorId is 0x21 or 0x22 && !ObdSelfTestText.HasNotRun(r))
            .GroupBy(static r => (r.MonitorId, r.TestId))
            .OrderBy(static g => g.Key)
            .Select(static g => g.OrderBy(static r => r.EvidenceReference!.TimestampTicks!.Value).Last()))
        {
            if (ObdSelfTestText.IsInside(result) != true)
            {
                continue; // Outside the limit is rule R1's finding.
            }

            bool signed = result.UnitAndScalingId >= 0x80;
            int Value(ushort raw) => signed ? (short)raw : raw;
            (int value, int low, int high) = (Value(result.RawTestValue), Value(result.RawMinLimit), Value(result.RawMaxLimit));
            int range = high - low;
            // A limit at the end of the scale is no limit.
            bool nearHigh = high != (signed ? short.MaxValue : ushort.MaxValue) && (high - value) * 20L < range;
            bool nearLow = low != (signed ? short.MinValue : 0) && (value - low) * 20L < range;
            if (nearHigh || nearLow)
            {
                output.Found(scope, MarginText, $"Monitor {result.MonitorId:X2}, test {result.TestId:X2}: {ObdSelfTestText.Describe(result)}",
                    DiagnosticFindingConfidence.Low, [result.EvidenceReference!]);
            }
            else
            {
                output.Passed();
            }
        }

        if (output.Limit("max_catalyst_bank_temp_delta") is not { } limit)
        {
            return;
        }

        foreach (string sensor in new[] { "sensor1", "sensor2" })
        {
            var pairs = Pairs(scope, $"obd.catalyst_temp_bank1_{sensor}", $"obd.catalyst_temp_bank2_{sensor}");
            if (pairs.Count >= RepeatedReadings)
            {
                decimal apart = Median(pairs.Select(static p => Math.Abs(p.First.Value - p.Second.Value)));
                Over(scope, output, limit, apart, BankHeatText, $"Catalyst {sensor} of bank 1 and bank 2 were a median {Number(apart)} degC apart.",
                    DiagnosticFindingConfidence.Low, References(pairs));
            }
        }
    }
}
