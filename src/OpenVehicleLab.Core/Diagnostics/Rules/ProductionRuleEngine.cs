using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// Runs the rules of <see cref="ProductionRuleCatalog"/> over a finished investigation. The same report always gives the
/// same answer. A rule without a cited limit does not run, and a rule without enough data says so: silence is never a pass.
/// </summary>
public static class ProductionRuleEngine
{
    /// <param name="report">An investigation that already has its calculated values.</param>
    /// <param name="thresholds">Cited limits. Without them only the rules that need none run.</param>
    /// <param name="priorMonitorResults">Self-test results of earlier sessions of the same car, oldest session first.</param>
    /// <param name="wheelSpeeds">Wheel speeds decoded from broadcasts of the same recording.</param>
    public static ProductionRuleEvaluationResult Evaluate(
        DiagnosticInvestigationReport report,
        RuleThresholdPack? thresholds = null,
        ImmutableArray<ObdMonitorTestResult> priorMonitorResults = default,
        ImmutableArray<WheelSpeedSample> wheelSpeeds = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var inputs = new RuleInputs(report);
        var findings = ImmutableArray.CreateBuilder<ProductionDiagnosticFinding>();
        var notAssessed = ImmutableArray.CreateBuilder<RuleNotAssessedEntry>();
        var disabled = ImmutableArray.CreateBuilder<string>();
        int judged = 0;

        foreach (DiagnosticRuleMetadata rule in ProductionRuleCatalog.All)
        {
            var output = new RuleOutput(rule, thresholds ?? RuleThresholdPack.Empty);
            if (!output.ReadLimits())
            {
                disabled.Add(rule.RuleId);
            }
            else
            {
                int limitNotes = output.NotAssessed.Count;
                Run(rule, inputs, output, priorMonitorResults.IsDefault ? [] : priorMonitorResults, wheelSpeeds.IsDefault ? [] : wheelSpeeds);
                if (!output.Judged && output.NotAssessed.Count == limitNotes)
                {
                    output.CouldNotJudge(null, inputs.DescribeAbsent(rule), [.. rule.RequiredSignals]);
                }
            }

            findings.AddRange(output.Findings);
            notAssessed.AddRange(output.NotAssessed);
            judged += output.Judged ? 1 : 0;
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"{findings.Count} findings. {judged} of {ProductionRuleCatalog.All.Length} rules judged. {disabled.Count} rules are off because no cited limit was given.");
        return new ProductionRuleEvaluationResult(findings.ToImmutable(), notAssessed.ToImmutable(), disabled.ToImmutable(), summary);
    }

    private static void Run(
        DiagnosticRuleMetadata rule,
        RuleInputs inputs,
        RuleOutput output,
        ImmutableArray<ObdMonitorTestResult> earlier,
        ImmutableArray<WheelSpeedSample> wheels)
    {
        switch (rule.RuleId)
        {
            case "R2":
                SelfJudgementRules.NarrowingMargin(inputs, earlier, output);
                return;
            case "R14":
                WheelSpeedRule.Evaluate(inputs, wheels, output);
                return;
        }

        Action<RuleScope, RuleOutput> check = rule.RuleId switch
        {
            "U1" => SensorIntegrityRules.EndOfScale,
            "U2" => SensorIntegrityRules.Frozen,
            "U3" => SensorIntegrityRules.ImpossibleJump,
            "U4" => SensorIntegrityRules.SupportContradiction,
            "R1" => SelfJudgementRules.OutsideLimit,
            "R3" => SelfJudgementRules.LampAgainstCodes,
            "R3b" => SelfJudgementRules.FreezeFrameAgainstNow,
            "R12" => SelfJudgementRules.Misfires,
            "R4" => EngineRules.ColdSoak,
            "R5" => EngineRules.WarmUp,
            "R6" => EngineRules.TrimAtTwoSpeeds,
            "R7" => EngineRules.BankImbalance,
            "R8" => EngineRules.SupplyVoltage,
            "R10" => EngineRules.PedalAndThrottle,
            "R11" => EngineRules.AirFlow,
            "R13" => EngineRules.OxygenSensors,
            "R15" => AirFuelAndCatalystRules.Wideband,
            "R16" => AirFuelAndCatalystRules.MisfirePattern,
            "R17" => AirFuelAndCatalystRules.Catalyst,
            "R18" => HybridBatteryRules.Evaluate,
            "R19" => DieselAndThermalRules.Exhaust,
            "R20" => DieselAndThermalRules.TwoCoolantSensors,
            "R21" => DieselAndThermalRules.PressureWithEngineOff,
            _ => throw new InvalidOperationException($"No check exists for rule '{rule.RuleId}'."),
        };
        foreach (RuleScope scope in inputs.Scopes)
        {
            check(scope, output);
        }
    }
}
