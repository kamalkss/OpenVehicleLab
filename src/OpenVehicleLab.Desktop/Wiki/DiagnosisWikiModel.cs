using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Wiki;

namespace OpenVehicleLab.Desktop.Wiki;

/// <summary>The search, its list and the chosen article. Use it from one thread.</summary>
public sealed class DiagnosisWikiModel
{
    private const string SensorFooter =
        "Sensor words built into OpenVehicleLab, with the public pages they were written from. General information, not a repair manual.";

    private CarKnowledge _knowledge = CarKnowledge.General;
    private ImmutableHashSet<string> _replayable = [];
    private Dictionary<string, int> _scores = [];
    private string? _selectedId;

    public DiagnosisWikiModel() => Search();

    public event EventHandler? Changed;

    public string Query { get; private set; } = string.Empty;

    public bool RelevantOnly { get; private set; }

    public bool HasRecording { get; private set; }

    public ImmutableArray<WikiSearchHit> Hits { get; private set; } = [];

    public WikiSearchHit? Selected => Hits.FirstOrDefault(h => h.Id == _selectedId);

    public WikiArticle? Article { get; private set; }

    public void Load(
        DiagnosticInvestigationReport report, BaselineComparisonResult? baseline, CarKnowledge knowledge, IEnumerable<string> replayable)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(knowledge);
        _knowledge = knowledge;
        _replayable = [.. replayable];
        HasRecording = report.SessionId is not null;
        RelevantOnly &= HasRecording;
        _scores = DiagnosisWikiSearch.Search(string.Empty, report, knowledge, baseline)
            .Where(static r => r.IsRelevantToRecording)
            .ToDictionary(static r => r.Id, static r => r.Score, StringComparer.Ordinal);
        Search();
    }

    public void SetQuery(string query)
    {
        Query = query;
        Search();
    }

    public void SetRelevantOnly(bool only)
    {
        RelevantOnly = only && HasRecording;
        Search();
    }

    public void Select(string? id)
    {
        if (id != _selectedId)
        {
            _selectedId = id;
            ShowArticle();
        }
    }

    /// <summary>Goes to a guide, also when the search or the filter would hide it.</summary>
    public void Open(string topicId)
    {
        Query = string.Empty;
        RelevantOnly = false;
        _selectedId = topicId;
        Search();
    }

    private void Search()
    {
        // The recording was weighed once when it was loaded. A stable sort keeps the search's own order within a weight.
        Hits =
        [
            .. DiagnosisWikiSearch.Search(Query, report: null, _knowledge)
                .Select(r => r with { Score = _scores.GetValueOrDefault(r.Id) })
                .Where(r => !RelevantOnly || r.IsRelevantToRecording)
                .OrderByDescending(static r => r.Score)
                .Select(static r => new WikiSearchHit(r.Id, r.Title, r.Subtitle, r.IsRelevantToRecording, r)),
        ];
        ShowArticle();
    }

    private void ShowArticle()
    {
        Article = Selected?.Result switch
        {
            { Topic: { } topic } => Guide(topic),
            { Fault: { } fault } => Code(fault),
            { Sensor: { } sensor } => Sensor(sensor),
            _ => null,
        };
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private WikiArticle Guide(WikiTopic topic)
    {
        var sections = new List<WikiArticleSection>
        {
            new("How it works", [topic.PlainPhysics]),
            new("What mimics it", Bullets(topic.WhatMimicsIt)),
            new("What proves it", Bullets(topic.WhatProvesIt)),
            new("Step-by-step checks",
            [
                .. topic.CheckSteps.Select(static s => string.Create(CultureInfo.InvariantCulture, $"{s.StepNumber}. {s.Action}\n     Why: {s.Why}")),
            ]),
        };
        if (GuidedTestCatalog.All.FirstOrDefault(t => t.Id == topic.RecommendedGuidedTestId) is { } test)
        {
            sections.Add(new("Guided test", [$"'{test.Name}' records what this guide talks about. It is offered when you read the car."]));
        }

        return new WikiArticle(
            topic.Title, topic.Subtitle, [.. sections],
            [.. topic.CheckSteps.Select(static s => s.SafetyNote).OfType<string>().Distinct(StringComparer.Ordinal)],
            topic.Disclaimer, Plottable(topic.RelatedSignalIds));
    }

    private static WikiArticle Code(DiagnosticKnowledgeEntry fault)
    {
        var sections = new List<WikiArticleSection> { new("What the code means", [fault.Summary]) };
        void Add(string heading, ImmutableArray<string> lines)
        {
            if (!lines.IsDefaultOrEmpty)
            {
                sections.Add(new(heading, Bullets(lines)));
            }
        }

        Add("Possible causes, none of them confirmed", fault.PotentialCauses);
        Add("Related parts", fault.RelatedComponents);
        Add("What would support it", fault.SupportingObservations);
        Add("What would speak against it", fault.ContradictoryObservations);
        string sources = string.Join("; ", fault.References.Select(static r => $"{r.Publisher}: {r.Title}"));
        return new WikiArticle(
            $"{fault.Code}: {fault.Title}", fault.ApplicableScope, [.. sections], [],
            $"Sources: {sources}. A code alone never proves that a part is broken.", []);
    }

    private WikiArticle Sensor(SensorInfo sensor)
    {
        var sections = new List<WikiArticleSection>
        {
            new("What it is", [sensor.Meaning ?? "No explanation is stored for this value."]),
        };
        if (sensor.WhyItMatters is { } why)
        {
            sections.Add(new("Why it matters", [why]));
        }

        string sources = sensor.Sources.IsDefaultOrEmpty ? "none stored" : string.Join("; ", sensor.Sources.Select(static s => $"{s.Publisher}: {s.Title}"));
        return new WikiArticle(sensor.Name, sensor.Group, [.. sections], [], $"{SensorFooter} Sources: {sources}.", Plottable([sensor.SignalId]));
    }

    private static ImmutableArray<string> Bullets(ImmutableArray<string> lines) => [.. lines.Select(static l => $"• {l}")];

    private ImmutableArray<string> Plottable(IEnumerable<string> signals) => [.. signals.Where(_replayable.Contains)];
}
