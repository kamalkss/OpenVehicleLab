using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>The limits that are part of the program. A file that is added later is checked here without a new test.</summary>
[TestFixture]
public sealed class BuiltInLimitsTests
{
    [Test]
    public void EveryBundledLimitsFileLoadsStrictly()
    {
        var assembly = typeof(CarKnowledge).Assembly;
        foreach (string name in assembly.GetManifestResourceNames().Where(static n => n.EndsWith("/limits.json", StringComparison.Ordinal)))
        {
            using var text = new StreamReader(assembly.GetManifestResourceStream(name)!);
            RuleThresholdPackLoadResult result = RuleThresholdPackLoader.LoadFromJson(text.ReadToEnd());

            Assert.That(result.Errors, Is.Empty, name);
        }
    }

    [Test]
    public void ACarsOwnLimitReplacesTheGeneralOneOfTheSameName()
    {
        var general = new RuleThresholdPack([Spec("max_bank_difference", 10m), Spec("max_trim_change", 8m)]);
        var car = new RuleThresholdPack([Spec("max_bank_difference", 5m)]);

        RuleThresholdPack used = CarKnowledge.Together(general, car);

        Assert.That(used.Thresholds.Select(static t => (t.ThresholdName, t.Value)),
            Is.EquivalentTo(new[] { ("max_bank_difference", 5m), ("max_trim_change", 8m) }));
    }

    private static RuleThresholdSpec Spec(string name, decimal value) => new("R", name, value, "%", "Invented", "page 1");
}
