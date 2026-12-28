using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Tests.Diagnostics;
using OpenVehicleLab.Desktop.Findings;

namespace OpenVehicleLab.Desktop.Tests.Findings;

/// <summary>Production rules on screen. Cars, readings and limits are invented; "physical" is only a label here.</summary>
[TestFixture]
public sealed class ProductionRulesModelTests
{
    private const string Limits = """
        {"formatVersion":"ovl.rule-thresholds.v1","thresholds":[
          {"ruleId":"R8","thresholdName":"min_running_voltage","value":13,"unit":"V","source":"Invented Handbook","citation":"page 1"}]}
        """;

    private string _folder = string.Empty;

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("ovl-rules-ui-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void WithoutCitedLimitsEveryGatedRuleIsListedAsOffWithItsReason()
    {
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());

        Assert.That(model.Findings.Where(f => f.RuleId == "R8"), Is.Empty);
        RuleNotAssessedRow[] off = [.. model.NotAssessed.Where(r => r.IsOff)];
        Assert.That(off.Select(r => r.RuleId).Distinct(), Is.EquivalentTo("R4 R5 R6 R7 R8 R10 R11 R13 R14 R15 R19 R21".Split(' ')));
        Assert.That(off.Select(r => r.State).Distinct(), Is.EqualTo("Off: no cited limit".Split('|')));
        Assert.That(off.Select(r => r.Reason), Has.All.Contains("this check is off because no limit was given"));
        Assert.That(off.First(r => r.RuleId == "R8").RuleName, Is.EqualTo("Supply voltage with the engine running"));
        Assert.That(model.NotAssessed.Where(r => !r.IsOff).Select(r => r.State).Distinct(), Is.EqualTo("Could not judge".Split('|')));
        Assert.That(model.LimitStatus, Does.Contain("No limits loaded"));
    }

    [Test]
    public async Task ACitedLimitSwitchesTheRuleOnForTheOpenRecording()
    {
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());

        Assert.That(await model.LoadLimitsAsync(Write("limits.json", Limits)), Is.True);
        ProductionFindingRow finding = model.Findings.Single(f => f.RuleId == "R8");
        Assert.That((finding.Confidence, finding.SourceEcu), Is.EqualTo(("Medium", "7E8")));
        Assert.That(finding.Threshold, Does.Contain("13"));
        Assert.That(finding.ThresholdSource, Does.Contain("Invented Handbook").And.Contain("page 1"));
        Assert.That(finding.CompetingHypotheses, Is.Not.Empty);
        Assert.That(finding.NextChecks, Is.Not.Empty);
        Assert.That(finding.EvidenceAppendIndices, Is.Not.Empty.And.Ordered);
        Assert.That(model.LimitStatus, Does.Contain("limits.json").And.Contain("1 cited limit").And.Contain("fit this car").And.Not.Contain(_folder));

        await model.RemoveLimitsAsync();
        Assert.That(model.Findings.Where(f => f.RuleId == "R8"), Is.Empty);
        Assert.That(model.LimitStatus, Does.Contain("No limits loaded"));
    }

    [Test]
    public async Task ARefusedFileShowsEveryErrorAndChangesNothing()
    {
        string bad = Write("bad.json", """
            {"formatVersion":"ovl.rule-thresholds.v1","thresholds":[
              {"ruleId":"R8","thresholdName":"min_running_voltage","value":13,"unit":"V","source":"","citation":""},
              {"ruleId":"R99","thresholdName":"x","value":1,"unit":"V","source":"a","citation":"b"}]}
            """);
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());
        int rows = model.NotAssessed.Count;

        Assert.That(await model.LoadLimitsAsync(bad), Is.False);
        Assert.That(model.LimitErrors, Has.Count.GreaterThanOrEqualTo(2));
        Assert.That(model.LimitStatus, Does.StartWith("Refused").And.Contain("bad.json").And.Contain("No limits are in use"));
        Assert.That((model.NotAssessed.Count, model.Findings.Any(f => f.RuleId == "R8")), Is.EqualTo((rows, false)));

        await model.LoadLimitsAsync(Write("limits.json", Limits));
        Assert.That(model.LimitErrors, Is.Empty);
        Assert.That(await model.LoadLimitsAsync(bad), Is.False);
        Assert.That(model.LimitStatus, Does.Contain("'limits.json' stays in use"));
        Assert.That(model.Findings.Any(f => f.RuleId == "R8"), Is.True);
    }

    [Test]
    public async Task LimitsStayForTheSameCarAndGoWithAnotherOne()
    {
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());
        await model.LoadLimitsAsync(Write("limits.json", Limits));

        model.Show(LowVoltage());
        await model.Pending;
        Assert.That(model.Findings.Any(f => f.RuleId == "R8"), Is.True);

        model.Show(LowVoltage() with { VehicleProfile = new VehicleApplicabilityProfile("other", "1") });
        await model.Pending;
        Assert.That(model.Findings.Any(f => f.RuleId == "R8"), Is.False);
        Assert.That(model.LimitStatus, Does.Contain("another car").And.Contain("No limits loaded"));
    }

    [Test]
    public async Task TheAnswerOfAnOlderRecordingNeverReplacesTheNewerOne()
    {
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());
        await model.LoadLimitsAsync(Write("limits.json", Limits));

        model.Show(LowVoltage());
        Task old = model.Pending;
        model.Show(new SyntheticRecording().Report(EvidenceOrigin.Physical));
        await Task.WhenAll(old, model.Pending);
        Assert.That(model.Findings, Is.Empty);
    }

    [Test]
    public async Task BuiltInLimitsAreUsedUntilThePersonsOwnFileReplacesThem()
    {
        var model = new ProductionRulesModel(_ => RuleThresholdPackLoader.LoadFromJson(Limits).Pack);
        model.Show(LowVoltage());
        await model.Pending;

        Assert.That(model.Findings.Select(f => f.RuleId), Has.Member("R8"));
        Assert.That(model.LimitStatus, Does.StartWith("Built-in cited limits").And.Contain("1 limit"));
        Assert.That(model.HasLimits, Is.False, "there is nothing of the person's own to remove");

        await model.LoadLimitsAsync(Write("limits.json", Limits));
        Assert.That(model.LimitStatus, Does.StartWith("Your own limits.json"));

        await model.RemoveLimitsAsync();
        Assert.That(model.LimitStatus, Does.StartWith("Built-in cited limits"));
        Assert.That(model.Findings.Select(f => f.RuleId), Has.Member("R8"));
    }

    [Test]
    public async Task ARefusedOwnFileSaysWhatIsUsedInstead()
    {
        var model = new ProductionRulesModel(_ => RuleThresholdPackLoader.LoadFromJson(Limits).Pack);
        model.Show(LowVoltage());

        Assert.That(await model.LoadLimitsAsync(Write("limits.json", "{}")), Is.False);

        Assert.That(model.LimitErrors, Is.Not.Empty);
        Assert.That(model.LimitStatus, Does.StartWith("Refused").And.Contain("limits.json").And.Contain("built-in cited limits are used instead"));
    }

    [Test]
    public void NoCarHasABuiltInLimitSoEveryGatedRuleStaysOff()
    {
        var model = new ProductionRulesModel();
        model.Show(LowVoltage());

        Assert.That(CarKnowledge.Cars.Append(CarKnowledge.General).Select(c => c.Limits.Thresholds.Length), Is.All.Zero,
            "no public source for these cars was verified; change this test together with the file that adds one");
        Assert.That(model.LimitStatus, Does.Contain("none built in"));
    }

    [Test]
    public void AnEmptyListIsNeverCalledAPass()
    {
        var model = new ProductionRulesModel();
        model.Show(new SyntheticRecording().Report(EvidenceOrigin.Physical));

        Assert.That(model.Findings, Is.Empty);
        Assert.That(model.FindingsNote, Does.Contain("not a pass"));
        Assert.That(model.NotAssessed.Select(r => r.RuleId).Distinct().Count(), Is.EqualTo(25), "every rule says why it is silent");
    }

    [Test]
    public void EvidenceOfAnotherSessionIsCountedButNotOfferedAsALink()
    {
        DiagnosticInvestigationReport report = LowVoltage();
        ProductionFindingRow row = ProductionFindingRow.From(
            Finding([Reference("s", 7), Reference("earlier", 3), Reference("s", 5), Reference("s", 7)]), report.SessionId);

        Assert.That(row.EvidenceAppendIndices, Is.EqualTo(new long[] { 5, 7 }));
        Assert.That(row.EvidenceNote, Does.Contain("1 reading of an earlier recording"));
    }

    private static DiagnosticInvestigationReport LowVoltage() => LowVoltageCar().Report(EvidenceOrigin.Physical);

    internal static SyntheticRecording LowVoltageCar()
    {
        var car = new SyntheticRecording();
        for (int i = 0; i < 4; i++)
        {
            car.Live(i, 0x0C, 0x0C, 0x80).Live(i + 0.1, 0x42, 0x2E, 0xE0);
        }

        return car;
    }

    private static DiagnosticEvidenceReference Reference(string session, long index) => new(session, index, 1, index, index, "7E8", "410C0C80", false);

    private static ProductionDiagnosticFinding Finding(DiagnosticEvidenceReference[] evidence) => new(
        "X", "1", "Invented", "Invented", DiagnosticFindingConfidence.Low, "7E8", 1, null, null, [.. evidence], [], [], "");

    private string Write(string name, string text)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllText(path, text);
        return path;
    }
}
