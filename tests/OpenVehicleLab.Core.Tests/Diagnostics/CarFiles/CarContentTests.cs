using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Tests.Diagnostics.CarFiles;

/// <summary>What the shipped car files say. A code or a sensor is explained only when two public documents that were read agree.</summary>
[TestFixture]
public sealed partial class CarContentTests
{
    private const string Definition = "CodeDefinition";

    private static readonly string[] WellKnown =
        ["P0011", "P0087", "P0113", "P0135", "P0171", "P0306", "P0335", "P0420", "P0456", "P0507", "P0606", "P0700", "P0741", "P2138", "P2646", "U0073", "U0121"];

    private static IEnumerable<CarKnowledge> Everything => CarKnowledge.Cars.Append(CarKnowledge.General);

    private static IEnumerable<DiagnosticKnowledgeEntry> AllFaults => Everything.SelectMany(static c => c.Faults);

    private static IReadOnlyList<SensorInfo> Sensors
    {
        get
        {
            string text = File.ReadAllText(Path.Combine(TestPaths.FindRepositoryRoot(), "vehicle-profiles", "common", "sensors.json"));
            return CarFileLoader.LoadSensors(text, CarFileLoader.CommonCar).Value!;
        }
    }

    private static IEnumerable<string> Texts => AllFaults
        .SelectMany(static f => (string[])[f.Title, f.Summary, f.ApplicableScope, .. f.PotentialCauses, .. f.RelatedComponents, .. f.OperatingConditions,
            .. f.SupportingObservations, .. f.ContradictoryObservations, .. f.MissingEvidence, .. f.RecommendedInvestigations, .. f.SafetyImplications])
        .Concat(Sensors.SelectMany(static s => (string[])[s.Name, s.Meaning ?? string.Empty, s.WhyItMatters ?? string.Empty]))
        .Distinct();

    [Test]
    public void EveryCodeHasTwoPublicSourcesForItsMeaning() =>
        Assert.That(AllFaults.Where(static f => PublicDocuments(f.References, Definition) < 2).Select(static f => f.Code), Is.Empty);

    [Test]
    public void ACommonCodeHasTwoDifferentPublishers() =>
        Assert.That(
            CarKnowledge.General.Faults
                .Where(static f => f.References.Where(static r => r.ClaimType == Definition).Select(static r => r.Publisher).Distinct().Count() < 2)
                .Select(static f => f.Code),
            Is.Empty);

    [Test]
    public void EverySensorSaysWhatItIsAndWhyItMattersFromTwoPublicSources() =>
        Assert.That(
            Sensors.Where(static s => s.Meaning is null || s.WhyItMatters is null || PublicDocuments(s.Sources, "SensorDefinition") < 2)
                .Select(static s => s.SignalId),
            Is.Empty);

    [Test]
    public void NoSourceIsClaimedThatNobodyRead()
    {
        DiagnosticSourceReference[] sources = [.. AllFaults.SelectMany(static f => f.References).Concat(Sensors.SelectMany(static s => s.Sources)).Distinct()];

        Assert.That(sources.Select(static s => s.Publisher), Has.None.Contains("SAE").And.None.Contains("ISO"));
        Assert.That(
            sources.Select(static s => DateOnly.ParseExact(s.RetrievalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
            Has.All.GreaterThanOrEqualTo(new DateOnly(2026, 12, 14)));
    }

    [Test]
    public void TheCommonCodesAreThere()
    {
        string[] codes = [.. CarKnowledge.General.Faults.Select(static f => f.Code)];

        Assert.That(codes, Has.Length.GreaterThanOrEqualTo(150));
        Assert.That(codes, Is.SupersetOf(WellKnown));
        Assert.That(codes, Is.Ordered);
    }

    [Test]
    public void NoTwoCodesOfOneFileHaveTheSameTitleOrMeaning()
    {
        foreach (CarKnowledge car in Everything)
        {
            Assert.That(car.Faults.Select(static f => f.Title), Is.Unique);
            Assert.That(car.Faults.Select(static f => f.Summary), Is.Unique);
        }
    }

    [Test]
    public void EveryCodeSaysWhatToCheckFirst() =>
        Assert.That(AllFaults.Where(static f => f.PotentialCauses.IsEmpty || f.RecommendedInvestigations.IsEmpty || f.ApplicableScope.Length == 0).Select(static f => f.Code), Is.Empty);

    /// <summary>A "normal" value needs the car maker's own data, which is not here.</summary>
    [Test]
    public void NoTextGivesAValueAsNormal() => Assert.That(Texts.Where(static t => ValueWithUnit().IsMatch(t)), Is.Empty);

    [Test]
    public void NoTextUsesWorkshopShorthand() => Assert.That(Texts.Where(static t => Shorthand().IsMatch(t)), Is.Empty);

    [TestCase("lexus-is250-2011", "P1604")]
    [TestCase("honda-crv-2015", "P1890")]
    [TestCase("lexus-is250-2011", "P1603")]
    [TestCase("lexus-is250-2011", "P1605")]
    public void AMakersCodeIsExplainedForItsOwnCarOnly(string id, string code)
    {
        foreach (CarKnowledge car in Everything)
        {
            Assert.That(car.Lookup(code, DtcNamespace.ManufacturerSpecific) is not null, Is.EqualTo(car.Car?.Id == id));
        }
    }

    [TestCase("B0001")]
    [TestCase("B0028")]
    public void AnAirbagCodeSaysNotToProbeTheCircuit(string code) =>
        Assert.That(CarKnowledge.General.Lookup(code, DtcNamespace.SaeJ2012Standard)?.SafetyImplications, Has.Some.Contains("Do not probe airbag circuits"));

    [TestCase("P0A0F")]
    [TestCase("P0A7F")]
    [TestCase("P0A80")]
    [TestCase("P0AA6")]
    public void AHybridCodeWarnsAboutHighVoltage(string code) =>
        Assert.That(CarKnowledge.General.Lookup(code, DtcNamespace.SaeJ2012Standard)?.SafetyImplications, Has.Some.Contains("High voltage"));

    /// <summary>The maker's documents cover other years, countries or models, so the text must say so.</summary>
    [Test]
    public void ACarsOwnTextSaysWhichCarsItsDocumentIsAbout()
    {
        DiagnosticKnowledgeEntry[] own = [.. CarKnowledge.Cars.SelectMany(static c => c.Faults)];

        Assert.That(own, Is.Not.Empty);
        Assert.That(own.Where(static f => !f.ApplicableScope.Contains("US market", StringComparison.Ordinal)).Select(static f => f.Code), Is.Empty);
        Assert.That(own.Where(static f => f.References.All(static r => r.ClaimType != "MakerBulletin" || r.Applicability.Length == 0)).Select(static f => f.Code), Is.Empty);
    }

    private static int PublicDocuments(ImmutableArray<DiagnosticSourceReference> sources, string claim) =>
        sources.Where(s => s.ClaimType == claim || s.ClaimType == "MakerBulletin")
            .Select(static s => s.DocumentOrUrl)
            .Where(static u => u.StartsWith("https://", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .Count();

    [GeneratedRegex(@"\d\s?(V|mV|volts?|kPa|MPa|bar|psi|°C|°F|rpm|RPM|%|ohms?|Ω|g/s|km/h|mph)\b")]
    private static partial Regex ValueWithUnit();

    /// <summary>Words that only a mechanic or a programmer knows. The code and the raw names are shown beside the text anyway.</summary>
    [GeneratedRegex(@"obd\.|\b(KOEO|OEM|DTC|PID|ECT|IAT|STFT|LTFT|TCM|ECM|PCM|MIL|CAN-H|CAN-L|Service 0\d)\b")]
    private static partial Regex Shorthand();
}
