using System.Globalization;
using System.Text;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>Files in the format ovl.rule-thresholds.v1. All limits are invented.</summary>
[TestFixture]
public sealed class RuleThresholdPackLoaderTests
{
    private const string Good = """{"ruleId":"R7","thresholdName":"max_bank_difference","value":10.5,"unit":"%","source":"Book","citation":"Page 1"}""";

    [Test]
    public void ACompleteFileSwitchesOnEveryRuleThatNeedsLimits()
    {
        string[] all = [.. ProductionRuleCatalog.All.SelectMany(static r => r.Thresholds.Select(t =>
            $$"""{"ruleId":"{{r.RuleId}}","thresholdName":"{{t.Name}}","value":{{(t.Name.StartsWith("min_", StringComparison.Ordinal) ? 1 : 2)}},"unit":"{{t.AllowedUnits[0]}}","source":"Book","citation":"Page 1"}"""))];
        RuleThresholdPackLoadResult result = RuleThresholdPackLoader.LoadFromJson(File(all));

        Assert.That(result.Errors, Is.Empty);
        Assert.That(result.Pack.Thresholds, Has.Length.EqualTo(all.Length));
        ProductionRuleEvaluationResult rules = new SyntheticRecording().Report(limits: result.Pack).ProductionRules!;
        Assert.That(rules.DisabledUnsourcedRules, Is.Empty);
    }

    [Test]
    public void ALoadedLimitIsUsedByItsRuleAndNamedInTheFinding()
    {
        RuleCase fault = RuleCases.All().First(c => c.RuleId == "R7" && c.Kind == RuleCaseKind.Fault);
        ProductionDiagnosticFinding finding = fault.Run(RuleThresholdPackLoader.LoadFromJson(File(Good)).Pack).Findings.Single(f => f.RuleId == "R7");

        Assert.That((finding.ThresholdUsed, finding.ThresholdSource), Is.EqualTo(("max_bank_difference = 10.5 %", "Book; Page 1")));
    }

    [TestCase("", "empty")]
    [TestCase("{", "not valid JSON")]
    [TestCase("[]", "object")]
    [TestCase("{}", "formatVersion")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v2","thresholds":[]}""", "formatVersion")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v1"}""", "thresholds")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v1","thresholds":[]}""", "no limit")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v1","thresholds":[],"notes":""}""", "'notes'")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v1","thresholds":[],"thresholds":[]}""", "twice")]
    [TestCase("""{"formatVersion":"ovl.rule-thresholds.v1","thresholds":[1]}""", "object")]
    public void ABadFileIsRefused(string json, string why) => AssertRefused(RuleThresholdPackLoader.LoadFromJson(json), why);

    [TestCase("\"citation\":\"Page 1\"", "\"citation\":\" \"", "citation")]
    [TestCase(",\"citation\":\"Page 1\"", "", "citation")]
    [TestCase("\"source\":\"Book\"", "\"source\":\"\"", "source")]
    [TestCase("\"source\":\"Book\",", "", "source")]
    [TestCase("\"source\":\"Book\"", "\"source\":\"Book\",\"note\":\"x\"", "'note'")]
    [TestCase("\"source\":\"Book\"", "\"source\":\"Book\",\"source\":\"Other\"", "twice")]
    [TestCase("\"source\":\"Book\"", "\"source\":5", "source")]
    [TestCase("\"value\":10.5", "\"value\":\"10.5\"", "value")]
    [TestCase("\"value\":10.5", "\"value\":0", "above zero")]
    [TestCase("\"value\":10.5", "\"value\":1e99", "value")]
    [TestCase("\"unit\":\"%\"", "\"unit\":\"V\"", "not in %")]
    [TestCase("R7", "R99", "R99")]
    [TestCase("max_bank_difference", "max_bank_diff", "max_bank_diff")]
    public void OneBadLimitRefusesTheWholeFile(string old, string replacement, string why)
    {
        const string Other = """{"ruleId":"R6","thresholdName":"max_trim_change","value":10,"unit":"%","source":"Book","citation":"Page 1"}""";
        AssertRefused(RuleThresholdPackLoader.LoadFromJson(File(Other, Good.Replace(old, replacement, StringComparison.Ordinal))), why);
    }

    [Test]
    public void ConflictingLimitsAreRefusedAndEqualOnesAreNot()
    {
        AssertRefused(RuleThresholdPackLoader.LoadFromJson(File(Good, Good.Replace("10.5", "11", StringComparison.Ordinal))), "two different limits");
        Assert.That(RuleThresholdPackLoader.LoadFromJson(File(Good, Good.Replace("Book", "Second book", StringComparison.Ordinal))).IsValid, Is.True);
    }

    [TestCase(15, 13)]
    [TestCase(14, 14)]
    public void ALowestLimitMustBeBelowTheHighest(int lowest, int highest)
    {
        static string Volts(string name, int value) => $$"""{"ruleId":"R8","thresholdName":"{{name}}","value":{{value}},"unit":"V","source":"Book","citation":"Page 1"}""";
        AssertRefused(RuleThresholdPackLoader.LoadFromJson(File(Volts("max_running_voltage", highest), Volts("min_running_voltage", lowest))), "must be below");
    }

    [Test]
    public void FilesAreBoundedAndErrorsDoNotShowTheFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "ovl-limits-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            string path = Path.Combine(folder, "limits.json");
            string json = File(Good);
            int free = RuleThresholdPackLoader.MaxJsonBytes - Encoding.UTF8.GetByteCount(json);

            System.IO.File.WriteAllText(path, json + new string(' ', free));
            Assert.That(RuleThresholdPackLoader.LoadFromFile(path).Pack.Thresholds.Single().Value, Is.EqualTo(10.5m));

            System.IO.File.WriteAllText(path, json + new string(' ', free + 1));
            RuleThresholdPackLoadResult large = RuleThresholdPackLoader.LoadFromFile(path);
            AssertRefused(large, "larger than 256 KiB");
            AssertRefused(RuleThresholdPackLoader.LoadFromJson(json + new string(' ', free + 1)), "larger than 256 KiB");

            System.IO.File.WriteAllText(path, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            Assert.That(RuleThresholdPackLoader.LoadFromFile(path).IsValid, Is.True);

            System.IO.File.WriteAllBytes(path, [0x7B, 0xFF, 0xFE]);
            AssertRefused(RuleThresholdPackLoader.LoadFromFile(path), "UTF-8");

            RuleThresholdPackLoadResult missing = RuleThresholdPackLoader.LoadFromFile(Path.Combine(folder, "none.json"));
            AssertRefused(missing, "could not be read");
            AssertRefused(RuleThresholdPackLoader.LoadFromFile(folder), "could not be read");
            Assert.That(string.Concat(missing.Errors.Concat(large.Errors)), Does.Not.Contain(folder));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Test]
    [NonParallelizable]
    public void NumbersDoNotDependOnThePcLanguage()
    {
        CultureInfo before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            Assert.That(RuleThresholdPackLoader.LoadFromJson(File(Good)).Pack.Thresholds.Single().Value, Is.EqualTo(10.5m));
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    private static string File(params string[] limits) => $$"""{"formatVersion":"ovl.rule-thresholds.v1","thresholds":[{{string.Join(',', limits)}}]}""";

    private static void AssertRefused(RuleThresholdPackLoadResult result, string why)
    {
        Assert.That(result.IsValid, Is.False);
        Assert.That(result.Pack.Thresholds, Is.Empty);
        Assert.That(result.Errors, Has.Some.Contains(why));
    }
}
