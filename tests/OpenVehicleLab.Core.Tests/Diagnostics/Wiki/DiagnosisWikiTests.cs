using System.Collections.Immutable;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Derived;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Schematics;
using OpenVehicleLab.Core.Diagnostics.Wiki;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Wiki;

/// <summary>The built-in guides and the search over them. All recordings are invented.</summary>
[TestFixture]
public sealed partial class DiagnosisWikiTests
{
    private static CarKnowledge Is250 => CarKnowledge.Cars.Single(static c => c.Car!.Id == "lexus-is250-2011");

    private static IEnumerable<string> Prose(WikiTopic topic) =>
    [
        topic.Title, topic.Subtitle, topic.PlainPhysics, topic.Disclaimer, .. topic.WhatMimicsIt, .. topic.WhatProvesIt,
        .. topic.CheckSteps.SelectMany(static s => new[] { s.Action, s.Why, s.SafetyNote ?? string.Empty }),
    ];

    [GeneratedRegex(@"\d\s*(%|°|deg\b|degC|[kM]?Pa\b|psi\b|bar\b|V\b|volts?\b|mA\b|A\b|amps?\b|m?ohms?\b|Nm\b|g/s|rpm\b|r/min|Hz\b|km/h|mph\b|ms\b|s\b|seconds?\b|minutes?\b|lambda\b)", RegexOptions.IgnoreCase)]
    private static partial Regex NumberWithUnit();

    [Test]
    public void EveryGuideIsCompleteHonestAndPointsAtThingsThatExist()
    {
        ImmutableArray<WikiTopic> all = DiagnosisWikiCatalog.All;
        var signals = DerivedSignalCatalog.All.Select(static d => d.SignalId).ToHashSet(StringComparer.Ordinal);
        string[] tests = [.. GuidedTestCatalog.All.Select(static t => t.Id)];

        Assert.That(all.Length, Is.InRange(16, 20));
        Assert.That(all.Select(static t => t.TopicId), Is.Unique);
        Assert.Multiple(() =>
        {
            foreach (WikiTopic topic in all)
            {
                Assert.That(topic.CheckSteps.Select(static s => s.StepNumber), Is.EqualTo(Enumerable.Range(1, topic.CheckSteps.Length)), topic.TopicId);
                Assert.That(topic.CheckSteps, Is.Not.Empty, topic.TopicId);
                Assert.That(topic.WhatMimicsIt, Is.Not.Empty, topic.TopicId);
                Assert.That(topic.WhatProvesIt, Is.Not.Empty, topic.TopicId);
                Assert.That(topic.Disclaimer, Does.Contain("general workshop guidance").And.Contain("not a repair manual"), topic.TopicId);
                Assert.That(topic.RecommendedGuidedTestId is null || tests.Contains(topic.RecommendedGuidedTestId), Is.True, topic.TopicId);
                Assert.That(topic.RelatedSignalIds.Where(s => CarKnowledge.General.Sensor(s) is null && !signals.Contains(s)), Is.Empty, topic.TopicId);
                Assert.That(Prose(topic).Where(text => NumberWithUnit().IsMatch(text)), Is.Empty, topic.TopicId);
            }
        });
    }

    [Test]
    public void EveryPartOfEveryPictureHasItsGuide()
    {
        var recording = new SyntheticRecording();
        for (byte monitor = 0xA2; monitor <= 0xA7; monitor++)
        {
            recording.Raw(1, "7E8", 0x06, monitor, $"46{monitor:X2}0B2400000000FFFF");
        }

        string[] linked =
        [
            .. SchematicDiagramBuilder.Build(recording.Report())
                .Concat(SchematicDiagramBuilder.Build(OfflineDiagnosticInvestigator.Investigate(null, [], null)))
                .SelectMany(static d => d.Nodes).Select(static n => n.WikiTopicId).Distinct(),
        ];

        Assert.That(linked, Is.SubsetOf(DiagnosisWikiCatalog.All.Select(static t => t.TopicId)));
    }

    [TestCase("P0301", "P0301", "misfire")]
    [TestCase("c1201", null, "bus-health")]
    [TestCase("vacuum leak", null, "fuel-trims")]
    [TestCase("coolant temperature", "obd.coolant_temp", "cooling")]
    public void SearchFindsGuidesCodesAndSensors(string query, string? entry, string guide)
    {
        string[] found = [.. DiagnosisWikiSearch.Search(query, null, CarKnowledge.General).Select(static r => r.Id)];

        Assert.That(found, Does.Contain(guide));
        if (entry is not null)
        {
            Assert.That(found, Does.Contain(entry));
        }
    }

    [Test]
    public void ACodeOfOneCarIsOnlyFoundForThatCarAndEveryCitedCodeCanBeFound()
    {
        Assert.That(DiagnosisWikiSearch.Search("P1604", null, Is250).Select(static r => r.Id), Does.Contain("P1604"));
        Assert.That(DiagnosisWikiSearch.Search("P1604", null, CarKnowledge.General).Select(static r => r.Id), Does.Not.Contain("P1604"));
        string[] every =
        [
            .. CarKnowledge.Cars.Append(CarKnowledge.General)
                .SelectMany(static car => DiagnosisWikiSearch.Search(string.Empty, null, car).Where(static r => r.Fault is not null))
                .Select(static r => r.Id).Distinct(),
        ];
        Assert.That(every, Is.SupersetOf(CarKnowledge.Cars.Append(CarKnowledge.General).SelectMany(static c => c.Faults).Select(static f => f.Code).Distinct()));
    }

    [Test]
    public void DriftFromEarlierRecordingsIsRelevantHereAsOnTheMap()
    {
        var drift = new SignalDriftResult("7E8", "obd.coolant_temp", null, "degC", default, DriftAssessment.OutsideBaselineBand,
            null!, null, null, null, null, false, "Invented.", [], []);
        var baseline = new BaselineComparisonResult(BaselineStatus.Ready, string.Empty, "s", [], [], [drift], [], []);

        DiagnosticInvestigationReport report = new SyntheticRecording().Live(1, 0x05, 125).Report();
        int Weight(BaselineComparisonResult? against) =>
            DiagnosisWikiSearch.Search(string.Empty, report, Is250, against).Single(static r => r.Id == "cooling").Score;

        Assert.That(Weight(baseline), Is.GreaterThan(Weight(null)));
    }

    [Test]
    public void WhatTheOpenRecordingShowsComesFirst()
    {
        DiagnosticInvestigationReport report = new SyntheticRecording()
            .Live(1, 0x06, 128).Live(1, 0x07, 128)
            .Raw(2, "7E8", 0x06, 0xA2, "46A20B2400190000FFFF")
            .Raw(2, "7E8", 0x06, 0x21, "4621800100C4000000C8")
            .Raw(3, "7E8", 0x03, null, "43010301")
            .Report();

        ImmutableArray<WikiSearchResult> found = DiagnosisWikiSearch.Search(string.Empty, report, Is250);

        WikiSearchResult[] first = [.. found.Take(3)];
        Assert.That(string.Join(' ', first.Select(static r => r.Id).Order(StringComparer.Ordinal)), Is.EqualTo("P0301 catalyst misfire"));
        Assert.That(first, Is.All.Matches<WikiSearchResult>(static r => r.IsRelevantToRecording));
        Assert.That(found.Single(static r => r.Id == "fuel-trims").IsRelevantToRecording, Is.True);
        Assert.That(found.Single(static r => r.Id == "hybrid").IsRelevantToRecording, Is.False);
    }
}
