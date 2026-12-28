using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.SensorCards;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Tests.Diagnostics.SensorCards;

/// <summary>A card says what was read, and says why when there is nothing. It never judges a value.</summary>
[TestFixture]
public sealed class SensorCardTests
{
    private const string WallClock = "import-wall-clock-unspecified-tz";
    private static readonly double[] TwoValues = [800, 900];
    private static readonly double[] OwnHighest = [2000, 86];
    private static readonly string[] EngineAndGearbox = ["7E8, usually the engine", "7E9, usually the gearbox"];

    [Test]
    public void ACardHasTheNewestTheLowestAndTheHighestValue()
    {
        SensorCard card = Card(Report(Read(1, 0x0C, "0C80"), Read(2, 0x0C, "1F40"), Read(3, 0x0C, "0E10")), "obd.engine_speed");

        Assert.Multiple(() =>
        {
            Assert.That(card.Name, Is.EqualTo("Engine speed"));
            Assert.That((card.Value, card.Unit, card.Lowest, card.Highest), Is.EqualTo(("900", "rpm", "800", "2000")));
            Assert.That(card.Group, Is.EqualTo(SensorGroup.Engine));
            Assert.That(card.Module, Is.Null, "one module needs no name");
            Assert.That(card.Graph.TotalValidPoints, Is.EqualTo(3));
            Assert.That(card.WhyNoGraph, Is.Null);
            Assert.That(card.Note, Is.Null);
        });
    }

    [Test]
    public void TemperaturesAreOneGroupAndUseTheDegreeSign()
    {
        SensorCard card = Card(Report(Read(1, 0x05, "7D")), "obd.coolant_temp");

        Assert.That((card.Group, card.Value, card.Unit), Is.EqualTo((SensorGroup.Temperature, "85", "°C")));
        Assert.That(card.WhyNoGraph, Does.StartWith("There is only one value"));
    }

    [TestCase("obd.short_term_fuel_trim_bank1", SensorGroup.Fuel)]
    [TestCase("obd.control_module_voltage", SensorGroup.Electrical)]
    [TestCase("obd.throttle_position", SensorGroup.Engine)]
    [TestCase("obd.vehicle_speed", SensorGroup.Other)]
    [TestCase("obd.engine_oil_temp", SensorGroup.Temperature)]
    public void EverySensorIsInOneOfFiveGroups(string signal, SensorGroup group) =>
        Assert.That(SensorCardBuilder.GroupOf(signal, null), Is.EqualTo(group));

    [Test]
    public void TwoModulesWithTheSameSensorAreTwoNamedCards()
    {
        SensorCard[] cards = [.. SensorCardBuilder.Build(Report(Read(1, 0x0D, "0A"), Read(2, 0x0D, "0B", "7E9"))).Where(static c => c.SignalId == "obd.vehicle_speed")];

        Assert.That(cards.Select(static c => c.Module), Is.EquivalentTo(EngineAndGearbox));
        Assert.That(cards.Select(static c => c.Key), Is.Unique);
    }

    [Test]
    public void AMissingValueSaysWhyAndIsNeverZero()
    {
        // The engine offers 0C and 05, and says that it does not offer 0B.
        var answers = new RecordedAnswers();
        answers.Add(
            new ObdRawEnvelopeV1(ObdRawPayloadKind.QueryNoResponse, ProvenanceVerification.Unverified, null, 0x01, 0x05, null, null, []),
            RecordKind.RawBytes);
        DiagnosticInvestigationReport report = Report(Read(1, 0x00, "18180000"), Read(2, 0x0C, "0C80")) with { Answers = answers };

        SensorCard coolant = Card(report, "obd.coolant_temp");
        SensorCard manifold = Card(report, "obd.intake_manifold_abs_pressure");
        Assert.Multiple(() =>
        {
            Assert.That(coolant.Value, Is.Null);
            Assert.That(coolant.Lowest, Is.Null);
            Assert.That(coolant.WhyNoValue, Is.EqualTo("Asked, but no answer."));
            Assert.That(manifold.WhyNoValue, Is.EqualTo("The car says it does not offer this."));
            Assert.That(Card(report, "obd.engine_oil_temp").WhyNoValue, Is.EqualTo("Not asked."));
        });
    }

    [Test]
    public void ANewerAnswerWithoutAValueIsMentioned()
    {
        DiagnosticInvestigationReport report = Report(Read(1, 0x0C, "0C80"), Read(2, 0x0C, "0C"));

        SensorCard card = Card(report, "obd.engine_speed");
        Assert.That(card.Value, Is.EqualTo("800"));
        Assert.That(card.Note, Does.Contain("last good value"));
    }

    [Test]
    public void AStateIsWordsWithoutLowestAndHighest()
    {
        SensorCard card = Card(Report(Read(1, 0x1C, "06")), "obd.obd_standard", byName: "standard");

        Assert.That(card.Value, Is.Not.Null.And.Not.StartWith("("));
        Assert.That((card.Unit, card.Lowest, card.Highest), Is.EqualTo((string.Empty, (string?)null, (string?)null)));
        Assert.That(card.WhyNoGraph, Does.Contain("not a number"));
    }

    [Test]
    public void CardsHaveNoTechnicalWordsAndUniqueKeys()
    {
        SensorCard[] cards = [.. SensorCardBuilder.Build(Report(
            Read(1, 0x00, "983BA011"), Read(2, 0x0C, "0C80"), Read(3, 0x01, "00076100"), Read(4, 0x03, "0200"), Read(5, 0x14, "5A80"), Read(6, 0x24, "80005000")))];

        Assert.That(cards.Select(static c => c.Key), Is.Unique);
        Assert.That(cards.Any(static c => c.Name.StartsWith("Oxygen sensor", StringComparison.Ordinal)), Is.True);
        foreach (string text in cards.SelectMany(static c => new[] { c.Name, c.Value, c.Note, c.WhyNoValue, c.WhyNoGraph, c.Module }).OfType<string>())
        {
            Assert.That(text, Does.Not.Match(@"\b(obd|ext)\.|\bPID\b|\bECU\b|0x|\bAFR\b|\bSys1\b"));
        }
    }

    [Test]
    public void GraphLabelsAreForPeople()
    {
        SensorCard card = Card(Report(Read(1, 0x05, "7D"), Read(2, 0x05, "7E")), "obd.coolant_temp");

        SignalChartProjection graph = SensorComparison.Build([card]).Graphs[0];
        Assert.That(graph.DisplayName, Is.EqualTo("Coolant temperature"));
        Assert.That(graph.SegmentRuns[0].Points[0].Label, Is.EqualTo("1 s | 85 °C"));
    }

    [Test]
    public void ComparedGraphsShareOneTimeScaleAndKeepTheirOwnValueScale()
    {
        DiagnosticInvestigationReport report = Report(Read(1, 0x0C, "0C80"), Read(3, 0x0C, "1F40"), Read(2, 0x05, "7D"), Read(6, 0x05, "7E"));

        SensorComparison both = SensorComparison.Build([Card(report, "obd.engine_speed"), Card(report, "obd.coolant_temp")]);
        Assert.That(both.Note, Is.Null);
        Assert.That(both.Graphs.Select(static g => (g.MinTime, g.MaxTime)), Is.All.EqualTo((1.0, 6.0)));
        Assert.That(both.Graphs.Select(static g => g.MaxValue), Is.EqualTo(OwnHighest));
    }

    [Test]
    public void GraphsOfDifferentTimesAreNotLinedUp()
    {
        DiagnosticInvestigationReport report = Imported("monotonic", Csv("a", 1, 1, 0), Csv("a", 2, 1, 1), Csv("b", 3, 2, 0), Csv("b", 4, 2, 1));

        SensorComparison both = SensorComparison.Build([Card(report, "imported.a"), Card(report, "imported.b")]);
        Assert.That(both.Note, Does.Contain("do not line up"));
        Assert.That(both.Graphs, Has.Length.EqualTo(2));
    }

    [Test]
    public void AGraphOfOnePartSaysThatThereAreMore()
    {
        DiagnosticInvestigationReport report = Imported("monotonic", Csv("a", 1, 1, 0), Csv("a", 2, 2, 0), Csv("a", 3, 2, 1));

        Assert.That(SensorComparison.Build([Card(report, "imported.a")]).Note, Does.Contain("2 separate parts"));
    }

    /// <summary>With a wall clock, time starts at the first row of the file and not at the first row of each sensor.</summary>
    [Test]
    public void SensorsOfAFileWithAWallClockStartAtTheSameMoment()
    {
        DiagnosticInvestigationReport report = Imported(WallClock, Csv("a", 1, 1, 100), Csv("a", 2, 1, 101), Csv("b", 3, 1, 105), Csv("b", 4, 1, 106));

        SignalChartProjection late = Card(report, "imported.b").Graph;
        Assert.That((late.MinTime, late.MaxTime), Is.EqualTo((5.0, 6.0)));
        Assert.That(late.SegmentRuns[0].Points.Select(static p => p.Value), Is.EqualTo(TwoValues));
    }

    private static SensorCard Card(DiagnosticInvestigationReport report, string signal, string? byName = null) =>
        SensorCardBuilder.Build(report).First(c => c.SignalId == signal || (byName is not null && c.Name.Contains(byName, StringComparison.OrdinalIgnoreCase)));

    private static DiagnosticResponseEnvelope Read(double second, byte id, string data, string module = "7E8") => new(
        module, 0x01, "41" + id.ToString("X2", CultureInfo.InvariantCulture) + data, id, PayloadKind: ObdRawPayloadKind.CompleteApplicationPayload,
        EvidenceReference: new DiagnosticEvidenceReference("s", (long)(second * 10), 1, (long)(second * 1000), 1, module, "00", IsManualInput: false));

    private static DiagnosticInvestigationReport Report(params DiagnosticResponseEnvelope[] replies) => OfflineDiagnosticInvestigator.Investigate(
        VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: replies, sessionId: "s", evidenceDigest: null,
        clockSegments: [new ClockSegment(1, "test", "monotonic", 1000)]);

    private static ImportedMeasurementObservation Csv(string name, long index, int part, long second) => new(
        "imported." + name, "x", CapabilityAvailability.Supported, SampleValidity.Valid, new FixedPointValue(index % 2 == 1 ? 800 : 900, 0),
        index, part, second * 1000, index, "import/csv");

    private static DiagnosticInvestigationReport Imported(string clock, params ImportedMeasurementObservation[] samples) => OfflineDiagnosticInvestigator.Investigate(
        VehicleApplicabilityProfile.Unknown, manualDtcs: null, responses: null, sessionId: "s", evidenceDigest: null,
        clockSegments: [new ClockSegment(1, "test", clock, 1000), new ClockSegment(2, "test", clock, 1000)], lossGapAppendIndices: [],
        importedMeasurements: [.. samples], totalPersistedSampleCount: samples.Length, acquisitionSummary: "test");
}
