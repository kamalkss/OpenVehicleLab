using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Derived;
using static OpenVehicleLab.Core.Diagnostics.Rules.RuleOutput;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Rules R1, R2, R3, R3b and R12: what the car says about itself, by its own limits.</summary>
internal static class SelfJudgementRules
{
    private const byte FirstCylinderMonitor = 0xA2;
    private const byte LastCylinderMonitor = 0xAD;
    private const byte MisfireAverage = 0x0B;
    private const byte MisfireThisCycle = 0x0C;
    private const byte CountUnit = 0x24;
    private static readonly TimeSpan LampTime = TimeSpan.FromSeconds(60);

    private static readonly RuleFindingText OutsideText = new(
        "Self-test outside the car's own limit",
        ["The result is old and the test has not run again since a repair", "The test ran under unusual conditions", "A real fault in the tested system"],
        ["Read the self-tests again after a normal drive", "Read stored and pending codes", "Look up this monitor and test number in the repair manual"],
        "The car gives the limit and the result. It does not say which part is at fault.",
        "The lowest and highest value the car sent with the result");

    private static readonly RuleFindingText NarrowingText = new(
        "Self-test result is moving towards its limit",
        ["Normal variation between drives", "Different temperature, fuel or driving", "A part that is slowly wearing"],
        ["Record another session under the same conditions", "Compare the related live values between the sessions"],
        "The result is still inside the limit. Any step towards it counts, however small, because no source says how much variation is normal.",
        "The car's own limit, compared between sessions");

    private static readonly RuleFindingText LampText = new(
        "Warning lamp or code count disagrees with the code list",
        ["Another module holds the code", "The state changed between the two readings", "The car answered the code list too briefly"],
        ["Read the lamp status and the code list again, one after the other", "Read pending and permanent codes", "Read codes from the other modules"],
        "The two readings can be up to 60 s apart.",
        "Both must agree (SAE J1979 Service 01 PID 01 and Service 03)");

    private static readonly RuleFindingText FreezeText = new(
        "Conditions were different when the code was stored",
        ["The code was stored on a different kind of drive, which is normal", "The fault only appears under the stored conditions"],
        ["Repeat the stored conditions safely and watch the same values"],
        "This is a comparison of facts, not a fault. It does not show what caused the code.",
        "Stored value outside everything seen live in this recording");

    private static readonly RuleFindingText MisfireText = new(
        "The car counted misfires",
        ["Ignition coil or spark plug", "Fuel injector", "Low compression", "Air leak near one cylinder", "A few misfires can be normal, for example after a cold start"],
        ["Read the counts again after a drive", "Swap the coil with another cylinder and see if the count follows", "Check the plug", "Test compression"],
        "The counts say which cylinder, never which part.",
        "More than zero");

    public static void OutsideLimit(RuleScope scope, RuleOutput output)
    {
        foreach (var test in scope.SelfTests.GroupBy(static r => (r.MonitorId, r.TestId, r.UnitAndScalingId)).OrderBy(static g => g.Key))
        {
            ObdMonitorTestResult[] results = [.. InTime(test)];
            (ObdMonitorTestResult Result, bool? Inside)[] judged = [.. results
                .Where(static r => !ObdSelfTestText.HasNotRun(r)).Select(static r => (r, ObdSelfTestText.IsInside(r)))];
            string name = Name(test.Key.MonitorId, test.Key.TestId);
            if (judged.LastOrDefault(static j => j.Inside == false).Result is { } outside)
            {
                string since = judged[^1].Inside == true ? " The last result was inside." : "";
                output.Found(scope, OutsideText, $"{name}: {ObdSelfTestText.Describe(outside)}.{since}",
                    DiagnosticFindingConfidence.High, new[] { outside.EvidenceReference!, judged[^1].Result.EvidenceReference! });
            }
            else if (judged.Any(static j => j.Inside == true))
            {
                output.Passed();
            }
            else
            {
                output.CouldNotJudge(scope, judged.Length == 0
                    ? $"{name} has not run: its value and limits are all zero"
                    : $"{name} cannot be compared with its limits, because it is not known if its unit is signed", ProductionRuleCatalog.SelfTests);
            }
        }
    }

    public static void NarrowingMargin(RuleInputs inputs, ImmutableArray<ObdMonitorTestResult> earlier, RuleOutput output)
    {
        // A session counts once, and results without a session name could be from this one.
        var sessions = earlier
            .Where(r => r.EvidenceReference?.SessionId is { Length: > 0 } id && id != inputs.Report.SessionId)
            .GroupBy(static r => r.EvidenceReference!.SessionId!, StringComparer.Ordinal)
            .ToList();
        if (sessions.Count == 0)
        {
            output.CouldNotJudge(null, "only one session was given; results of at least one earlier session are needed", ProductionRuleCatalog.SelfTests);
            return;
        }

        foreach (RuleScope scope in inputs.Scopes.Where(static s => s.SelfTests.Count > 0))
        {
            bool compared = false;
            foreach (var test in scope.SelfTests.GroupBy(static r => (r.MonitorId, r.TestId, r.UnitAndScalingId)).OrderBy(static g => g.Key))
            {
                ObdMonitorTestResult now = InTime(test).Last();
                var history = new List<(ObdMonitorTestResult Result, decimal Margin)>();
                foreach (var session in sessions)
                {
                    if (session.LastOrDefault(r => IsSameTest(r, now, scope.Ecu)) is { } before && ObdSelfTestText.MarginToLimit(before) is { } then)
                    {
                        history.Add((before, then));
                    }
                }

                if (history.Count == 0 || ObdSelfTestText.MarginToLimit(now) is not { } left)
                {
                    continue;
                }

                compared = true;
                history.Add((now, left));
                bool narrows = history.Zip(history.Skip(1)).All(static pair => pair.Second.Margin < pair.First.Margin);
                if (narrows && left >= 0m)
                {
                    output.Found(scope, NarrowingText,
                        $"{Name(now.MonitorId, now.TestId)}: the distance to the limit was {string.Join(", then ", history.Select(static h => Number(h.Margin)))}.",
                        history.Count >= RepeatedReadings ? DiagnosticFindingConfidence.Medium : DiagnosticFindingConfidence.Low,
                        history.Select(static h => h.Result.EvidenceReference!));
                }
            }

            if (compared)
            {
                output.Passed();
            }
            else
            {
                output.CouldNotJudge(scope, "no earlier session has a result of the same test with the same limits and a known unit", ProductionRuleCatalog.SelfTests);
            }
        }
    }

    public static void LampAgainstCodes(RuleScope scope, RuleOutput output)
    {
        if (scope.LampStatuses.Count == 0 && scope.StoredCodeLists.Count == 0)
        {
            return;
        }

        if (scope.LampStatuses.Count == 0 || scope.StoredCodeLists.Count == 0)
        {
            string missing = scope.LampStatuses.Count == 0 ? ProductionRuleCatalog.LampStatus : ProductionRuleCatalog.StoredCodes;
            output.CouldNotJudge(scope, $"{missing} was not read completely from this ECU on this clock", missing);
            return;
        }

        var pairs = new List<(ObdMonitorStatus Lamp, ImmutableArray<string> Codes, DiagnosticEvidenceReference List, bool Agrees)>();
        foreach ((ImmutableArray<string> codes, DiagnosticEvidenceReference list) in scope.StoredCodeLists)
        {
            ObdMonitorStatus lamp = scope.LampStatuses.MinBy(s => Math.Abs((decimal)Ticks(s.EvidenceReference) - Ticks(list)))!;
            if (scope.Live.Fits(Ticks(lamp.EvidenceReference), Ticks(list), LampTime))
            {
                pairs.Add((lamp, codes, list, lamp.ConfirmedDtcCount == codes.Length && !(lamp.MilOn && codes.IsEmpty)));
            }
        }

        if (pairs.Count == 0)
        {
            output.CouldNotJudge(scope, "the lamp status and the code list were not read within 60 s of each other", ProductionRuleCatalog.LampStatus);
        }
        else if (pairs.LastOrDefault(static p => !p.Agrees) is { Lamp: { } lamp } wrong)
        {
            string plural = lamp.ConfirmedDtcCount == 1 ? "code" : "codes";
            output.Found(scope, LampText,
                $"The warning lamp is {(lamp.MilOn ? "on" : "off")} and counts {Number(lamp.ConfirmedDtcCount)} {plural}, but the list holds {Number(wrong.Codes.Length)} codes" +
                $"{(wrong.Codes.IsEmpty ? "" : $": {string.Join(", ", wrong.Codes)}")}.",
                pairs.Any(static p => p.Agrees) ? DiagnosticFindingConfidence.Medium : DiagnosticFindingConfidence.High,
                new[] { lamp.EvidenceReference!, wrong.List });
        }
        else
        {
            output.Passed();
        }
    }

    public static void FreezeFrameAgainstNow(RuleScope scope, RuleOutput output)
    {
        if (scope.FreezeReadings.Count == 0)
        {
            return;
        }

        (ImmutableArray<string> codes, DiagnosticEvidenceReference list) = scope.StoredCodeLists.LastOrDefault(static l => !l.Codes.IsEmpty);
        if (list is null)
        {
            output.CouldNotJudge(scope, $"{ProductionRuleCatalog.StoredCodes} holds no code from this ECU on this clock", ProductionRuleCatalog.StoredCodes);
            return;
        }

        bool compared = false;
        foreach (var frame in scope.FreezeReadings.GroupBy(static f => f.Frame).OrderBy(static g => g.Key))
        {
            var words = new List<string>();
            var evidence = new List<DiagnosticEvidenceReference> { list };
            foreach (DecodedDiagnosticMeasurement stored in frame.Select(static f => f.Reading).DistinctBy(static r => r.SignalId))
            {
                IReadOnlyList<DerivedInputReading> live = scope.Get(stored.SignalId);
                if (live.Count == 0 || !DerivedInputReading.TryToDecimal(stored.Value!.Value, out decimal then))
                {
                    continue;
                }

                compared = true;
                DerivedInputReading lowest = live.MinBy(static r => r.Value)!;
                DerivedInputReading highest = live.MaxBy(static r => r.Value)!;
                if (then < lowest.Value || then > highest.Value)
                {
                    words.Add($"{stored.SignalId} {Number(then)} {stored.Unit} then, {Number(lowest.Value)} to {Number(highest.Value)} {stored.Unit} now");
                    evidence.AddRange([stored.EvidenceReference!, lowest.Reference, highest.Reference]);
                }
            }

            if (words.Count > 0)
            {
                output.Found(scope, FreezeText, $"Freeze frame {Number(frame.Key)}, with {string.Join(", ", codes)} stored: {string.Join("; ", words)}.",
                    DiagnosticFindingConfidence.Low, evidence);
            }
        }

        if (compared)
        {
            output.Passed();
        }
        else
        {
            output.CouldNotJudge(scope, "no value of the freeze frame was also read live from this ECU on this clock", ProductionRuleCatalog.FreezeFrame);
        }
    }

    public static void Misfires(RuleScope scope, RuleOutput output)
    {
        ObdMonitorTestResult[] counts = [.. scope.SelfTests.Where(static r =>
            r is { MonitorId: >= FirstCylinderMonitor and <= LastCylinderMonitor, TestId: MisfireAverage or MisfireThisCycle, UnitAndScalingId: CountUnit })];
        if (counts.Length == 0)
        {
            return;
        }

        ObdMonitorTestResult[] ran = [.. counts.Where(static r => !ObdSelfTestText.HasNotRun(r))];
        if (ran.Length == 0)
        {
            output.CouldNotJudge(scope, "the misfire counters have not run: their values and limits are all zero", ProductionRuleCatalog.SelfTests);
            return;
        }

        ObdMonitorTestResult[] latest = [.. ran.GroupBy(static r => (r.TestId, r.MonitorId)).OrderBy(static g => g.Key).Select(static g => InTime(g).Last())];
        ObdMonitorTestResult[] misfiring = [.. latest.Where(static r => r.RawTestValue > 0)];
        if (misfiring.Length == 0)
        {
            output.Passed();
            return;
        }

        string words = string.Join("; ", misfiring.GroupBy(static r => r.TestId).Select(static test =>
            (test.Key == MisfireAverage ? "average of the last ten drives, " : "this or the last drive, ")
            + string.Join(", ", test.Select(static r => $"cylinder {Number(r.MonitorId - FirstCylinderMonitor + 1)}: {Number(r.RawTestValue)}"))));
        int cylinders = latest.Select(static r => r.MonitorId).Distinct().Count();
        output.Found(scope, MisfireText,
            $"Misfires counted by the car in {Number(misfiring.Select(static r => r.MonitorId).Distinct().Count())} of {Number(cylinders)} cylinders read. {char.ToUpperInvariant(words[0])}{words[1..]}.",
            misfiring.Any(static r => ObdSelfTestText.IsInside(r) == false) ? DiagnosticFindingConfidence.Medium : DiagnosticFindingConfidence.Low,
            misfiring.Select(static r => r.EvidenceReference!));
    }

    private static bool IsSameTest(ObdMonitorTestResult before, ObdMonitorTestResult now, string ecu) =>
        before.SourceEcu?.Trim() == ecu
        && (before.MonitorId, before.TestId, before.UnitAndScalingId, before.RawMinLimit, before.RawMaxLimit)
            == (now.MonitorId, now.TestId, now.UnitAndScalingId, now.RawMinLimit, now.RawMaxLimit);

    private static IOrderedEnumerable<ObdMonitorTestResult> InTime(IEnumerable<ObdMonitorTestResult> results) =>
        results.OrderBy(static r => Ticks(r.EvidenceReference));

    private static long Ticks(DiagnosticEvidenceReference? reference) => reference!.TimestampTicks!.Value;

    private static string Name(byte monitor, byte test) => $"Monitor {monitor:X2}, test {test:X2}";
}
