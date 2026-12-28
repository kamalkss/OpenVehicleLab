using System.Collections.Immutable;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Diagnostics.Schematics;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Schematics;

/// <summary>The four system pictures of a recording. All replies are invented.</summary>
[TestFixture]
public sealed class SchematicDiagramBuilderTests
{
    private const byte Coolant = 0x05;

    private static SchematicNode Node(ImmutableArray<SchematicDiagram> all, string id) =>
        all.SelectMany(static d => d.Nodes).Single(n => n.NodeId == id);

    private static SyntheticRecording Monitor(SyntheticRecording recording, byte monitor, byte test, byte unit, ushort value, ushort max) =>
        recording.Raw(1, "7E8", 0x06, monitor, $"46{monitor:X2}{test:X2}{unit:X2}{value:X4}0000{max:X4}");

    private static SyntheticRecording V6(ushort cylinder1)
    {
        var recording = new SyntheticRecording();
        for (byte cylinder = 0; cylinder < 6; cylinder++)
        {
            Monitor(recording, (byte)(0xA2 + cylinder), 0x0B, 0x24, cylinder == 0 ? cylinder1 : (ushort)0, 0xFFFF);
        }

        // A reading of bank 2 is what shows that the engine has two banks.
        return Monitor(recording.Live(1, 0x08, 128), 0x21, 0x80, 0x01, 196, 200);
    }

    [Test]
    public void WithNothingReadEveryPartIsNotReadAndTheLayoutCanStillBeLookedAt()
    {
        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(OfflineDiagnosticInvestigator.Investigate(null, [], null));

        Assert.That(all.Select(static d => d.Kind), Is.EqualTo(Enum.GetValues<SchematicSystemKind>()));
        Assert.That(all.SelectMany(static d => d.Nodes).Select(static n => n.State), Is.All.EqualTo(SchematicNodeState.NotRead));
        Assert.That(all.SelectMany(static d => d.Nodes).Select(static n => n.NodeId), Is.Unique);
        foreach (SchematicDiagram diagram in all)
        {
            Assert.That(diagram.Edges.Select(static e => e.FromNodeId).Concat(diagram.Edges.Select(static e => e.ToNodeId)).Distinct(), Is.SubsetOf(diagram.Nodes.Select(static n => n.NodeId)));
            Assert.That(diagram.Nodes, Is.All.Matches<SchematicNode>(
                n => n.X >= 0 && n.Y >= 0 && n.X + n.Width <= diagram.CanvasWidth && n.Y + n.Height <= diagram.CanvasHeight));
        }
    }

    [Test]
    public void AValidReadingWithNoFindingIsObservedAndNeverCalledHealthy()
    {
        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(new SyntheticRecording().Live(1, Coolant, 125).Report());

        SchematicNode coolant = Node(all, "cool.engine");
        Assert.That(coolant.State, Is.EqualTo(SchematicNodeState.Observed));
        Assert.That(coolant.LiveSummary, Does.Contain("85").And.Contain("degC"));
        Assert.That(coolant.PrimarySignalIds, Does.Contain("obd.coolant_temp"));
        Assert.That(Node(all, "cool.ambient").State, Is.EqualTo(SchematicNodeState.NotRead));
        string words = string.Join(' ', all.SelectMany(static d => d.Nodes.SelectMany(static n => new[] { n.Title, n.Subtitle, n.LiveSummary }).Append(d.SummaryLine)));
        Assert.That(words, Does.Not.Contain("ealthy").And.Not.Contain("Pass"));
    }

    [Test]
    public void AQuestionWithoutAnAnswerIsMissingAndNotObserved()
    {
        var silent = new DiagnosticResponseEnvelope("7E8", 0x01, string.Empty, ExpectedParameterId: Coolant, PayloadKind: ObdRawPayloadKind.QueryTimeout);

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(OfflineDiagnosticInvestigator.Investigate(null, null, [silent]));

        Assert.That(Node(all, "cool.engine").State, Is.EqualTo(SchematicNodeState.MissingOrInvalid));
    }

    [TestCase(false, SchematicNodeState.Borderline)]
    [TestCase(true, SchematicNodeState.Fault)]
    public void AV6WithMisfiresAndASmallCatalystMarginMarksThoseParts(bool codes, SchematicNodeState expected)
    {
        SyntheticRecording recording = V6(25);
        if (codes)
        {
            recording.Raw(2, "7E8", 0x03, null, "430203010420");
        }

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(recording.Report());

        Assert.That(Node(all, "air.cyl1").State, Is.EqualTo(expected));
        Assert.That(Node(all, "air.cyl1").LiveSummary, Does.Contain("25"));
        Assert.That(Node(all, "exhaust.cat1").State, Is.EqualTo(expected));
        Assert.That(Node(all, "air.cyl3").State, Is.EqualTo(SchematicNodeState.Observed));
        Assert.That(Node(all, "exhaust.cat2").State, Is.EqualTo(SchematicNodeState.NotRead));
        SchematicDiagram air = all[0];
        Assert.That(air.Subtitle, Does.Contain("Bank 1 [1, 3, 5]").And.Contain("Bank 2 [2, 4, 6]"));
        Assert.That(Node(all, "air.cyl1").Y, Is.EqualTo(Node(all, "air.cyl5").Y).And.Not.EqualTo(Node(all, "air.cyl2").Y));
    }

    [TestCase(5)]
    [TestCase(6)]
    public void WithoutAnythingOfASecondBankTheCylindersAreNotSplitIntoBanks(int cylinders)
    {
        var recording = new SyntheticRecording();
        for (int i = 0; i < cylinders; i++)
        {
            Monitor(recording, (byte)(0xA2 + i), 0x0B, 0x24, 0, 0xFFFF);
        }

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(recording.Report());

        Assert.That(all[0].Subtitle, Is.EqualTo($"{cylinders} cylinders"));
        Assert.That(all.SelectMany(static d => d.Nodes).Select(static n => n.NodeId), Does.Not.Contain("exhaust.cat2").And.Not.Contain("air.trim2"));
    }

    [Test]
    public void ATypedInCodeIsShownAsTypedInAndIsNotAFaultOfTheCar()
    {
        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(OfflineDiagnosticInvestigator.Investigate(null, ["P0115"], null));

        SchematicNode coolant = Node(all, "cool.engine");
        Assert.That(coolant.State, Is.EqualTo(SchematicNodeState.NotRead));
        Assert.That(coolant.LiveSummary, Does.Contain("Typed in, not read from the car: P0115"));
        Assert.That(coolant.RelatedDtcs, Is.Empty);
        Assert.That(string.Join(' ', coolant.Reasons), Does.Not.Contain("car reports"));
    }

    [Test]
    public void AFindingAboutOneBankDoesNotMarkTheOtherThroughASharedValue()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording()
            .Live(1, 0x13, 0x33).Live(1, 0x44, 0x80, 0x00).Live(1, 0x34, 0x80, 0, 0x80, 0).Live(1, 0x38, 0x80, 0, 0x80, 0).Report();
        DiagnosticEvidenceReference commanded =
            report.DecodedMeasurements.First(static m => m.SignalId == "obd.commanded_air_fuel_equiv_ratio").EvidenceReference!;
        DiagnosticEvidenceReference bank2 = report.OxygenSensorReadings.First(static o => o.ConventionalBank == 2).EvidenceReference!;
        var finding = new ProductionDiagnosticFinding("R15", "1", "Invented", "Invented bank 2 finding.", DiagnosticFindingConfidence.Medium,
            "7E8", 1, null, null, [commanded, bank2], [], [], string.Empty);

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(
            report with { ProductionRules = new ProductionRuleEvaluationResult([finding], [], [], string.Empty) });

        Assert.That(Node(all, "exhaust.af2").State, Is.EqualTo(SchematicNodeState.Fault));
        Assert.That(Node(all, "exhaust.af1").State, Is.EqualTo(SchematicNodeState.Observed));
    }

    [Test]
    public void TwoModulesAnsweringTheSameQuestionAreNamed()
    {
        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(
            new SyntheticRecording().Live(1, Coolant, "7E8", 125).Live(1, Coolant, "7E9", 90).Report());

        Assert.That(Node(all, "cool.engine").LiveSummary, Does.Contain("(7E8): 85").And.Contain("(7E9): 50"));
    }

    [Test]
    public void FourCylinderCountersGiveOneBankOfFour()
    {
        var recording = new SyntheticRecording();
        for (byte monitor = 0xA2; monitor <= 0xA5; monitor++)
        {
            Monitor(recording, monitor, 0x0B, 0x24, 0, 0xFFFF);
        }

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(recording.Report());

        string[] ids = [.. all.SelectMany(static d => d.Nodes).Select(static n => n.NodeId)];
        Assert.That(ids.Where(static i => i.StartsWith("air.cyl", StringComparison.Ordinal)), Is.EqualTo(Enumerable.Range(1, 4).Select(static i => $"air.cyl{i}")));
        Assert.That(ids, Does.Not.Contain("exhaust.cat2").And.Not.Contain("air.trim2"));
    }

    [Test]
    public void DriftFromEarlierRecordingsIsBorderline()
    {
        var drift = new SignalDriftResult("7E8", "obd.coolant_temp", null, "degC", default, DriftAssessment.OutsideBaselineBand,
            null!, null, null, null, null, false, "Invented.", [], []);
        var baseline = new BaselineComparisonResult(BaselineStatus.Ready, string.Empty, "s", [], [], [drift], [], []);

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(new SyntheticRecording().Live(1, Coolant, 125).Report(), baseline);

        Assert.That(Node(all, "cool.engine").State, Is.EqualTo(SchematicNodeState.Borderline));
    }

    [Test]
    public void EachModuleHeardIsOnTheBusPictureWithItsCodesAndSilence()
    {
        static DiagnosticResponseEnvelope Speed(string ecu) => new(ecu, 0x01, "410C0000", ExpectedParameterId: 0x0C);
        static DiagnosticResponseEnvelope Silence(string ecu) =>
            new(ecu, 0x01, string.Empty, ExpectedParameterId: 0x0C, PayloadKind: ObdRawPayloadKind.QueryTimeout);

        ImmutableArray<SchematicDiagram> all = SchematicDiagramBuilder.Build(OfflineDiagnosticInvestigator.Investigate(null, null,
            [new DiagnosticResponseEnvelope("7B8", 0x03, "43015201"), Speed("7E9"), Silence("7E9"), Silence("7E9"), Speed("7E8")]));

        Assert.That(Node(all, "bus.7B8").State, Is.EqualTo(SchematicNodeState.Fault));
        Assert.That(Node(all, "bus.7B8").RelatedDtcs, Does.Contain("C1201"));
        Assert.That(Node(all, "bus.7E9").State, Is.EqualTo(SchematicNodeState.Borderline));
        Assert.That(Node(all, "bus.7E9").LiveSummary, Does.Contain("stopped answering"));
        Assert.That(Node(all, "bus.7E8").State, Is.EqualTo(SchematicNodeState.Observed));
    }
}
