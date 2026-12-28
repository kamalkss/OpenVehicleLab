using System.Globalization;
using System.Text.Json;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-59. The cases are in <see cref="RuleCases"/>.</summary>
[TestFixture]
public sealed class ProductionRuleEngineTests
{
    private static IEnumerable<TestCaseData> Cases() => RuleCases.All().Select(static c => new TestCaseData(c).SetArgDisplayNames(c.ToString()));

    private static IEnumerable<string> GatedRules() => ProductionRuleCatalog.All.Where(static r => r.RequiresCitedThresholds).Select(static r => r.RuleId);

    private static RuleCase Case(string rule, string name) => RuleCases.All().Single(c => c.RuleId == rule && c.Name == name);

    [TestCaseSource(nameof(Cases))]
    public void RuleGivesTheExpectedAnswer(object value)
    {
        var expected = (RuleCase)value;
        ProductionRuleEvaluationResult result = expected.Run();
        ProductionDiagnosticFinding[] findings = [.. result.Findings.Where(f => f.RuleId == expected.RuleId)];
        string[] reasons = [.. result.NotAssessed.Where(n => n.RuleId == expected.RuleId).Select(n => $"{n.Reason} [{string.Join(", ", n.MissingInputs)}]")];

        if (expected.Confidence is null)
        {
            Assert.That(findings.Select(f => f.Summary), Is.Empty);
            string offChecks = "no limit was given";
            Assert.That(reasons.Where(r => !r.Contains(offChecks, StringComparison.Ordinal)),
                expected.Kind == RuleCaseKind.Missing ? Has.Some.Contains(expected.Says) : Is.Empty);
            return;
        }

        Assert.That(findings, Has.Length.EqualTo(1));
        ProductionDiagnosticFinding finding = findings[0];
        Assert.That(finding.Summary, Does.Contain(expected.Says));
        Assert.That(finding.Confidence, Is.EqualTo(expected.Confidence));
        Assert.That(finding.EvidenceReferences, Is.Not.Empty.And.Unique);
        Assert.That(finding.EvidenceReferences.Where(r => r.SessionId == "s").All(r => r.SourceEcu == finding.SourceEcu && r.ClockSegmentId == finding.ClockSegmentId), Is.True);
        Assert.That(finding.CompetingHypotheses, Has.Length.GreaterThanOrEqualTo(2));
        Assert.That(finding.NextCheapestChecks, Is.Not.Empty);
        Assert.That(finding.Limitations, Is.Not.Empty);
        Assert.That(finding.ThresholdUsed, Is.Not.Empty);
        Assert.That(finding.ThresholdSource, expected.Limits is null ? Is.Not.Empty : Is.EqualTo("Invented for this test; Page 1"));
    }

    [Test]
    public void EveryRuleHasAllFourKindsOfCase()
    {
        foreach (DiagnosticRuleMetadata rule in ProductionRuleCatalog.All)
        {
            Assert.That(RuleCases.All().Where(c => c.RuleId == rule.RuleId).Select(c => c.Kind).Distinct(),
                Is.EquivalentTo(Enum.GetValues<RuleCaseKind>()), rule.RuleId);
        }

        Assert.That(ProductionRuleCatalog.All.Select(r => r.RuleId), Is.Unique.And.Exactly(25).Items);
    }

    // ---- limits need a source ----

    [TestCaseSource(nameof(GatedRules))]
    public void AFaultStaysUnjudgedWithoutACitedLimit(string rule)
    {
        RuleCase fault = RuleCases.All().First(c => c.RuleId == rule && c.Kind == RuleCaseKind.Fault);
        RuleThresholdPack[] unusable = [RuleThresholdPack.Empty, new(default), fault.Pack(source: ""), fault.Pack(citation: " ")];
        foreach (RuleThresholdPack pack in unusable)
        {
            ProductionRuleEvaluationResult result = fault.Run(pack);
            Assert.That(result.Findings.Where(f => f.RuleId == rule), Is.Empty);
            Assert.That(result.DisabledUnsourcedRules, Is.EqualTo(GatedRules()));
            Assert.That(result.NotAssessed.Where(n => n.RuleId == rule).SelectMany(n => n.MissingInputs),
                Is.EquivalentTo(ProductionRuleCatalog.All.Single(r => r.RuleId == rule).Thresholds.Select(t => t.Name)));
        }

        Assert.That(fault.Run().DisabledUnsourcedRules, Does.Not.Contain(rule));
    }

    [TestCase(10, "degF", "not in degC")]
    [TestCase(0, "degC", "above zero")]
    [TestCase(-5, "degC", "above zero")]
    public void AnUnusableLimitIsRefused(int value, string unit, string why)
    {
        var pack = new RuleThresholdPack([new("R4", "max_cold_soak_difference", value, unit, "Book", "Page 1")]);
        ProductionRuleEvaluationResult result = Case("R4", "coolant far above the air").Run(pack);

        Assert.That(result.DisabledUnsourcedRules, Does.Contain("R4"));
        Assert.That(result.NotAssessed.Single(n => n.RuleId == "R4").Reason, Does.Contain(why));
    }

    [Test]
    public void TwoDifferentCitedLimitsAreRefusedAndTwoEqualOnesAreNot()
    {
        static RuleThresholdSpec Limit(decimal value) => new("R4", "max_cold_soak_difference", value, "degC", "Book", "Page 1");
        RuleCase fault = Case("R4", "coolant far above the air");

        Assert.That(fault.Run(new([Limit(10), Limit(40)])).DisabledUnsourcedRules, Does.Contain("R4"));
        Assert.That(fault.Run(new([Limit(10), Limit(10)])).Findings.Select(f => f.RuleId), Does.Contain("R4"));
    }

    [Test]
    public void OneCitedLimitSwitchesOnOnlyItsOwnCheck()
    {
        ProductionRuleEvaluationResult result = Case("R8", "low").Run();

        Assert.That(result.DisabledUnsourcedRules, Does.Not.Contain("R8"));
        Assert.That(result.NotAssessed.Where(n => n.RuleId == "R8").SelectMany(n => n.MissingInputs),
            Is.EquivalentTo("max_running_voltage max_voltage_spread max_supply_drop".Split(' ')));
    }

    [TestCase(15, 13)]
    [TestCase(14, 14)]
    public void ALowestLimitThatIsNotBelowTheHighestSwitchesBothOff(int lowest, int highest)
    {
        RuleCase car = Case("R8", "low") with { Limits = [("min_running_voltage", lowest, "V"), ("max_running_voltage", highest, "V")] };
        ProductionRuleEvaluationResult result = car.Run();

        Assert.That(result.Findings, Is.Empty);
        Assert.That(result.DisabledUnsourcedRules, Does.Contain("R8"));
        Assert.That(result.NotAssessed.Count(n => n.RuleId == "R8" && n.Reason.Contains("must be below", StringComparison.Ordinal)), Is.EqualTo(2));
    }

    [Test]
    public void SpacesInARawReplyDoNotChangeTheAnswer()
    {
        // The sensor list (PID 1D) was read long before the engine was warm. It is not one of the readings to judge.
        SyntheticRecording Car(string list) => Upstream(new SyntheticRecording().Raw(0, "7E8", 0x01, 0x1D, list));
        static SyntheticRecording Upstream(SyntheticRecording car)
        {
            car.Live(100, 0x05, 130).Live(100, 0x03, 0x02, 0x00);
            for (int i = 0; i < 12; i++)
            {
                car.Live(100 + (i * 0.25), 0x16, 0xA0, 0x80);
            }

            return car.Live(102.75, 0x05, 130).Live(102.75, 0x03, 0x02, 0x00);
        }

        RuleCase Judge(string list) => new("R13", RuleCaseKind.Fault, "", Car(list), Limits: [("min_switching_rate", 0.5m, "Hz")]);
        Assert.That(Judge("411D0F").Run().Findings.Count(f => f.RuleId == "R13"), Is.EqualTo(1));
        Assert.That(Judge("41 1D 0F").Run().Findings.Count(f => f.RuleId == "R13"), Is.EqualTo(1));
    }

    // ---- confidence ----

    [Test]
    public void OnlyTheCarsOwnJudgementIsEverHigh()
    {
        ProductionDiagnosticFinding[] all = [.. RuleCases.All().SelectMany(c => c.Run().Findings)];

        Assert.That(all.Where(f => f.Confidence == DiagnosticFindingConfidence.High).Select(f => f.RuleId).Distinct(), Is.EquivalentTo("R1 R3".Split(' ')));
        Assert.That(all.Select(f => f.RuleId).Distinct().Count(), Is.EqualTo(25));
    }

    // ---- isolation ----

    [Test]
    public void ReadingsOfTwoModulesOrTwoClocksNeverMeet()
    {
        (string, decimal, string)[] limit = [("max_cold_soak_difference", 10, "degC")];
        SyntheticRecording modules = new SyntheticRecording().Live(0, 0x0C, 0, 0).Live(0.1, 0x05, "7E8", 90).Live(0.2, 0x0F, "7E9", 60);
        SyntheticRecording clocks = new SyntheticRecording().Live(0, 0x0C, 0, 0).Live(0.1, 0x05, 90).Segment(2).Live(0.2, 0x0F, 60);
        SyntheticRecording jump = new SyntheticRecording().Live(1, 0x05, "7E8", 60).Live(2, 0x05, "7E9", 160).Segment(2).Live(2, 0x05, "7E8", 160);

        foreach (SyntheticRecording car in new[] { modules, clocks, jump })
        {
            Assert.That(new RuleCase("R4", RuleCaseKind.Missing, "", car, Limits: limit).Run().Findings, Is.Empty);
        }
    }

    [Test]
    public void TheHybridEstimateAloneNeverCountsAsAJudgement()
    {
        ProductionRuleEvaluationResult result = new SyntheticRecording().Live(1, 0x5B, 0xFF).Live(2, 0x5B, 0xFF).Report().ProductionRules!;

        Assert.That(result.Findings, Is.Empty);
        Assert.That(result.NotAssessed.Where(n => n.RuleId == "R18").Select(n => n.Reason), Has.Some.Contains("car's own estimate"));
    }

    [Test]
    public void AnUnconfirmedHybridDefinitionIsNotJudged()
    {
        var car = new SyntheticRecording { HvLevel = 1 }.Hv(1, SyntheticRecording.BlockMin, 1500).Hv(1.1, SyntheticRecording.BlockMax, 1400);
        Assert.That(car.Report().ProductionRules!.Findings, Is.Empty);
    }

    [Test]
    public void TheNewRulesDoNotJoinTwoModulesOrTwoClocks()
    {
        var modules = new SyntheticRecording().Live(1, 0x3C, "7E8", 0x14, 0xB4).Live(1.1, 0x3D, "7E9", 0x11, 0x30);
        var clocks = new SyntheticRecording().Live(1, 0x0C, 0, 0).Live(1.1, 0x0B, 90).Segment(2).Live(1.2, 0x33, 100);
        (string, decimal, string)[] temps = [("max_catalyst_bank_temp_delta", 10, "degC")];
        (string, decimal, string)[] baro = [("max_key_on_map_baro_delta", 5, "kPa")];

        Assert.That(new RuleCase("R17", RuleCaseKind.Missing, "", modules, Limits: temps).Run().Findings, Is.Empty);
        Assert.That(new RuleCase("R21", RuleCaseKind.Missing, "", clocks, Limits: baro).Run().Findings, Is.Empty);
    }

    [Test]
    public void LampAndCodeListOfDifferentModulesAreNotCompared()
    {
        var car = new SyntheticRecording().Live(1, 0x01, "7E8", 0x81, 0, 0, 0).Raw(2, "7E9", 0x03, null, "4300");
        Assert.That(car.Report().ProductionRules!.Findings, Is.Empty);
    }

    [Test]
    public void AFreezeFrameNeverEntersALiveRule()
    {
        var car = new SyntheticRecording().Live(1, 0x05, 60).Raw(2, "7E8", 0x02, 0x05, "42050000").Live(3, 0x05, 60);
        Assert.That(car.Report().ProductionRules!.Findings, Is.Empty);
    }

    [Test]
    public void ReadingsWithoutAModuleNameOrAClockAreNotJudged()
    {
        var unnamed = new SyntheticRecording().Raw(1, null, 0x06, 0x21, "46218001012C000000C8").Live(1, 0x05, ecu: null, 0x00);
        var noClock = new SyntheticRecording(clockKind: null).Raw(1, "7E8", 0x06, 0x21, "46218001012C000000C8").Live(1, 0x05, 0x00);

        foreach ((SyntheticRecording car, string why) in new[] { (unnamed, "no ECU name"), (noClock, "no usable time") })
        {
            ProductionRuleEvaluationResult result = car.Report().ProductionRules!;
            Assert.That(result.Findings, Is.Empty);
            Assert.That(result.NotAssessed.Single(n => n.RuleId == "R1").Reason, Does.Contain(why));
            Assert.That(result.NotAssessed.Single(n => n.RuleId == "U1").Reason, Does.Contain(why));
        }
    }

    // ---- details ----

    [Test]
    public void SupplyDropIsJudgedOnceAnAdapterVoltageExists()
    {
        RuleCase drop = Case("R8", "adapter voltage never recorded"); // Module voltage 14.000 V at 0 s.
        DiagnosticInvestigationReport report = drop.Car.Report();
        var adapter = new AdapterVoltageReading(new FixedPointValue(147, -1), 1, 0, new("s", 99, 1, 0, 99, "7E8", "14.7V", false));
        report = report with { DerivedSignals = DerivedSignalEvaluator.Evaluate(report, [adapter]) };

        ProductionDiagnosticFinding finding = ProductionRuleEngine.Evaluate(report, drop.Pack()).Findings.Single();
        Assert.That(finding.Summary, Does.Contain("0.7 V"));
        Assert.That(finding.ThresholdUsed, Is.EqualTo("max_supply_drop = 0.5 V"));
    }

    [Test]
    public void ALaterGoodSelfTestDoesNotHideAnEarlierBadOne()
    {
        var car = new SyntheticRecording().Raw(1, "7E8", 0x06, 0x21, "46218001012C000000C8").Raw(9, "7E8", 0x06, 0x21, "462180010064000000C8");
        ProductionDiagnosticFinding finding = car.Report().ProductionRules!.Findings.Single(f => f.RuleId == "R1");

        Assert.That(finding.Summary, Does.Contain("last result was inside"));
        Assert.That(finding.EvidenceReferences.Select(r => r.AppendIndex), Is.EqualTo(new long?[] { 1, 2 }));
    }

    [Test]
    public void NoReadingsMeansNothingWasJudged()
    {
        ProductionRuleEvaluationResult result = new SyntheticRecording().Report().ProductionRules!;

        Assert.That(result.Findings, Is.Empty);
        Assert.That(result.NotAssessed.Select(n => n.RuleId).Distinct(), Is.EquivalentTo(ProductionRuleCatalog.All.Select(r => r.RuleId)));
        Assert.That(result.Summary, Is.EqualTo("0 findings. 0 of 25 rules judged. 12 rules are off because no cited limit was given."));
    }

    [Test]
    [NonParallelizable]
    public void TheAnswerDoesNotDependOnThePcLanguage()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        static string All() => string.Join('\n', RuleCases.All().Select(static c => JsonSerializer.Serialize(c.Run())));
        string first = All();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fa-IR");
            Assert.That(All(), Is.EqualTo(first));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
