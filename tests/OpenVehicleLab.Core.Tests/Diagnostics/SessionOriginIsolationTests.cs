using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

/// <summary>CAR-59. The demonstration rules may only ever judge invented data.</summary>
[TestFixture]
public sealed class SessionOriginIsolationTests
{
    /// <summary>Coolant at -40 degC, 20 % between the banks, 11 V with the engine running: four demonstration rules react.</summary>
    private static SyntheticRecording Extreme() => new SyntheticRecording()
        .Live(1, 0x0C, 0x0D, 0x48).Live(1.1, 0x05, 0x00).Live(1.2, 0x0F, 0x41)
        .Live(1.3, 0x07, 0x9A).Live(1.4, 0x09, 0x80).Live(1.5, 0x42, 0x2A, 0xF8);

    [TestCase(EvidenceOrigin.Physical)]
    [TestCase(EvidenceOrigin.Unknown)]
    public void DemonstrationRulesNeverRunUnlessTheDataIsInvented(EvidenceOrigin origin)
    {
        DiagnosticInvestigationReport report = Extreme().Report(origin);

        Assert.That(report.CalculatedFindings.Count(f => f.IsSyntheticDemonstration), Is.Zero);
        Assert.That(report.CalculatedFindings, Is.Empty);
        Assert.That(report.RuleAssessmentNotes, Has.Length.EqualTo(1).And.Some.Contains("Demonstration rules did not run"));
        Assert.That(report.MissingInformation, Has.None.Contains("ECT sensor connector"));
    }

    [Test]
    public void DemonstrationRulesStillRunOnInventedData()
    {
        string rules = string.Join(' ', Extreme().Report(EvidenceOrigin.Synthetic).CalculatedFindings.Select(f => f.RuleId).Order(StringComparer.Ordinal));

        Assert.That(rules, Is.EqualTo("ovl.rule.demo.ect_iat_disagreement ovl.rule.demo.ect_out_of_range " +
            "ovl.rule.demo.fuel_trim_bank_imbalance ovl.rule.demo.voltage_out_of_demo_band"));
    }

    [Test]
    public void AnOriginThatNobodyGaveCountsAsUnknown()
    {
        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown, null, [new DiagnosticResponseEnvelope("7E8", 0x01, "410500")]);

        Assert.That(report.CalculatedFindings, Is.Empty);
    }
}
