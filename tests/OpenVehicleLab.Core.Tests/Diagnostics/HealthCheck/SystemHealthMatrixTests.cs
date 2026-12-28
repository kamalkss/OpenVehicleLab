using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Diagnostics.Rules;

namespace OpenVehicleLab.Core.Tests.Diagnostics.HealthCheck;

/// <summary>The module table and the hints that link codes of different modules. All replies are invented.</summary>
[TestFixture]
public sealed class SystemHealthMatrixTests
{
    private static readonly string[] Linked = ["7E9", "7E8"];

    private static DiagnosticResponseEnvelope Codes(string ecu, string hex) => new(ecu, 0x03, hex);

    private static DiagnosticResponseEnvelope Speed(string ecu) => new(ecu, 0x01, "410C0000", ExpectedParameterId: 0x0C);

    private static DiagnosticResponseEnvelope Silence(string ecu) =>
        new(ecu, 0x01, string.Empty, ExpectedParameterId: 0x0C, PayloadKind: ObdRawPayloadKind.QueryTimeout);

    private static DiagnosticInvestigationReport Report(string? maker, params DiagnosticResponseEnvelope[] replies) =>
        OfflineDiagnosticInvestigator.Investigate(
            maker is null ? null : new VehicleApplicabilityProfile("synthetic-car", "1.0", manufacturer: maker, model: "Demo"), null, replies);

    [Test]
    public void EveryModuleHeardHasOneStatusAndNoneIsCalledHealthy()
    {
        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(Report("Toyota",
            Codes("7E8", "43010301"), Codes("7B8", "4300"), new DiagnosticResponseEnvelope("7C8", 0x01, "410500", ExpectedParameterId: 0x05), Speed("7E9"), Silence("7E9"), Silence("7E9")));

        Assert.That(matrix.Rows.Select(static r => (r.ModuleId, r.Status)), Is.EqualTo(new[]
        {
            ("7B8", SystemHealthStatus.NoFaultsObserved),
            ("7C8", SystemHealthStatus.NotAsked),
            ("7E8", SystemHealthStatus.FaultsPresent),
            ("7E9", SystemHealthStatus.DroppedOut),
        }));
        string words = string.Join(' ', matrix.Rows.Select(static r => r.Summary).Append(matrix.Notice));
        Assert.That(words, Does.Not.Contain("ealthy").And.Not.Contain("Pass"));
        Assert.That(words, Does.Contain("No faults observed").And.Contain("never asked"));
    }

    [TestCase("Toyota", "43010301", true)]
    [TestCase(null, "43010301", true)]
    [TestCase("Honda", "43010301", false)]
    [TestCase("Toyota", "4300", false)]
    [TestCase("Toyota", "4301C100", false)]
    public void C1201IsHintedAsSecondaryOnlyBesideAnEnginePowertrainCode(string? maker, string engine, bool hinted)
    {
        DiagnosticInvestigationReport report = Report(maker, Codes("7E8", engine), Codes("7B8", "43015201"));

        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(report);

        Assert.That(matrix.Links.Any(static l => l.Code == "C1201" && l.Hint.Contains("investigate", StringComparison.Ordinal)), Is.EqualTo(hinted));
        Assert.That(matrix.Rows.Single(static r => r.ModuleId == "7B8").Codes, Does.Contain("C1201"), "the code is never hidden");
    }

    [Test]
    public void ALostCommunicationCodeIsLinkedToASilentModuleAndToASupplyVoltageFinding()
    {
        DiagnosticInvestigationReport report = Report(null, Codes("7E8", "4301C100"), Speed("7E9"), Silence("7E9"), Silence("7E9"));
        var voltage = new ProductionDiagnosticFinding("R8", "1", "Supply voltage", "Low.", DiagnosticFindingConfidence.Low,
            "7E8", 1, null, null, [], [], [], string.Empty);
        report = report with { ProductionRules = new ProductionRuleEvaluationResult([voltage], [], [], string.Empty) };

        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(report);

        Assert.That(matrix.Links.Where(static l => l.Code == "U0100").Select(static l => l.RelatedModuleId), Is.EquivalentTo(Linked));
    }

    [Test]
    public void DroppedOutIsAFieldOfTheRowEvenWhenTheModuleAlsoReportsFaults()
    {
        SystemHealthMatrix matrix = SystemHealthMatrixBuilder.Build(Report(null,
            Codes("7E8", "4301C100"), Speed("7E9"), Codes("7E9", "43010700"), Silence("7E9"), Silence("7E9")));

        SystemHealthRow silent = matrix.Rows.Single(static r => r.ModuleId == "7E9");
        Assert.That((silent.Status, silent.DroppedOut), Is.EqualTo((SystemHealthStatus.FaultsPresent, true)));
        Assert.That(matrix.Rows.Single(static r => r.ModuleId == "7E8").DroppedOut, Is.False);
        Assert.That(matrix.Links.Where(static l => l.Code == "U0100").Select(static l => l.RelatedModuleId), Does.Contain("7E9"));
    }

    [Test]
    public void TheCheckUpShowsTheTableOnlyWhenThereIsSomethingToTable()
    {
        static CheckUpSection? Section(DiagnosticInvestigationReport report) =>
            CheckUpBuilder.Build(report, "test", "Complete").Sections.FirstOrDefault(static s => s.Topic == CheckUpTopic.SystemHealth);

        Assert.That(Section(Report(null, Speed("7E8"))), Is.Null);
        CheckUpSection shown = Section(Report("Toyota", Codes("7E8", "43010301"), Codes("7B8", "43015201")))!;
        Assert.That(shown.Items.Select(static i => i.Title), Has.Some.Contains("C1201"));
        Assert.That(shown.Items, Has.Length.EqualTo(3));
    }
}
