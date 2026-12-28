using System.IO;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Desktop.Findings;
using OpenVehicleLab.Desktop.LimitsStudio;
using OpenVehicleLab.Desktop.Tests.Findings;

namespace OpenVehicleLab.Desktop.Tests.LimitsStudio;

/// <summary>The limits a person types in. Every number, source and page here is invented.</summary>
[TestFixture]
public sealed class LimitsStudioModelTests
{
    private string _folder = string.Empty;

    private string Target => Path.Combine(_folder, "car", "limits.json");

    [SetUp]
    public void CreateFolder() => _folder = Directory.CreateTempSubdirectory("ovl-studio-").FullName;

    [TearDown]
    public void RemoveFolder() => Directory.Delete(_folder, recursive: true);

    [Test]
    public void EveryLimitOfEveryRuleHasABlankRowWithAPlainHint()
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);

        Assert.That(
            model.Rows.Select(static r => (r.RuleId, r.ThresholdName)),
            Is.EqualTo(ProductionRuleCatalog.All.SelectMany(static r => r.Thresholds.Select(t => (r.RuleId, t.Name)))));
        Assert.That(model.Rows.All(static r => r.ValueText.Length + r.Source.Length + r.Citation.Length == 0), Is.True);
        Assert.That(model.Rows.Select(static r => r.ValidationError), Has.All.Empty);
        Assert.That(model.Rows.Where(static r => r.PlainHint == LimitDraftRow.FallbackHint).Select(static r => r.ThresholdName), Is.Empty);
        Assert.That(model.Rows.Select(static r => r.PlainHint), Has.None.Matches(@"\d\s?(V|kPa|°C|%|Hz|km/h)\b"));
        Assert.That(model.LoadProblem, Is.Empty);
    }

    [TestCase("13", "", "page 1", "who published")]
    [TestCase("13", "Invented", "", "where it is written")]
    [TestCase("", "Invented", "page 1", "number")]
    [TestCase("thirteen", "Invented", "page 1", "number")]
    [TestCase("13,5", "Invented", "page 1", "dot")]
    [TestCase("0", "Invented", "page 1", "above zero")]
    public void AHalfFilledRowSaysWhatIsWrongAtOnceAndNothingIsSaved(string value, string source, string citation, string why)
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        LimitDraftRow row = Row(model, "min_running_voltage");

        (row.ValueText, row.Source, row.Citation) = (value, source, citation);

        Assert.That(row.ValidationError, Does.Contain(why));
        Assert.That(model.Summary, Does.Contain("R8"));
        Assert.That(model.TrySave(Target, out IReadOnlyList<string> errors), Is.False);
        Assert.That(errors, Has.Some.Contains(why));
        Assert.That(File.Exists(Target), Is.False);
    }

    [Test]
    public void ALowestThatIsNotBelowItsHighestIsFlaggedOnBothRows()
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        Fill(Row(model, "min_running_voltage"), "15");
        Fill(Row(model, "max_running_voltage"), "14");

        Assert.That(Row(model, "min_running_voltage").ValidationError, Does.Contain("must be below"));
        Assert.That(Row(model, "max_running_voltage").ValidationError, Does.Contain("must be below"));
        Assert.That(model.TrySave(Target, out _), Is.False);
    }

    [Test]
    public void AnEmptyFormIsNotSaved()
    {
        Assert.That(LimitsStudioModel.Load(Target).TrySave(Target, out IReadOnlyList<string> errors), Is.False);
        Assert.That(errors, Has.Some.Contains("No limit is filled in"));
        Assert.That(File.Exists(Target), Is.False);
    }

    [Test]
    public void OnlyFilledRowsAreSavedAndTheyComeBackWhenOpenedAgain()
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        Fill(Row(model, "min_running_voltage"), "13.20");

        Assert.That(model.TrySave(Target, out IReadOnlyList<string> errors), Is.True, string.Join(" ", errors));

        Assert.That(RuleThresholdPackLoader.LoadFromFile(Target).Pack.Thresholds.Select(static t => t.ThresholdName), Is.EqualTo("min_running_voltage".Split()));
        LimitDraftRow again = Row(LimitsStudioModel.Load(Target), "min_running_voltage");
        Assert.That((again.ValueText, again.Unit, again.Source, again.Citation), Is.EqualTo(("13.20", "V", "Invented Handbook", "page 1")));
    }

    [Test]
    public void ARefusedOldFileIsSaidAndItsRowsStayBlank()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Target)!);
        File.WriteAllText(Target, "{}");

        LimitsStudioModel model = LimitsStudioModel.Load(Target);

        Assert.That(model.LoadProblem, Does.Contain("could not be read").And.Not.Contain(_folder));
        Assert.That(model.Rows.Select(static r => r.ValueText), Has.All.Empty);
    }

    [Test]
    public void ClearRemovesTheFileAndEmptiesTheRows()
    {
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        Fill(Row(model, "min_running_voltage"), "13");
        model.TrySave(Target, out _);

        Assert.That(model.TryClear(Target, out _), Is.True);

        Assert.That(File.Exists(Target), Is.False);
        Assert.That(model.Rows.Select(static r => r.ValueText + r.Source + r.Citation), Has.All.Empty);
        Assert.That(model.TryClear(Target, out _), Is.True, "clearing what is not there is no error");
    }

    [Test]
    public async Task ASavedLimitSwitchesTheRuleOnForTheOpenRecording()
    {
        var rules = new ProductionRulesModel();
        rules.Show(ProductionRulesModelTests.LowVoltageCar().Report(EvidenceOrigin.Physical));
        LimitsStudioModel model = LimitsStudioModel.Load(Target);
        Fill(Row(model, "min_running_voltage"), "13");
        model.TrySave(Target, out _);

        Assert.That(await rules.LoadLimitsAsync(Target), Is.True);

        Assert.That(rules.Findings.Select(static f => f.RuleId), Has.Member("R8"));
    }

    private static LimitDraftRow Row(LimitsStudioModel model, string name) => model.Rows.Single(r => r.ThresholdName == name);

    private static void Fill(LimitDraftRow row, string value) => (row.ValueText, row.Source, row.Citation) = (value, "Invented Handbook", "page 1");
}
