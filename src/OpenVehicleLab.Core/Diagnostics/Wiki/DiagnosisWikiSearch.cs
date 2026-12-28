using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Diagnostics.Schematics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Core.Diagnostics.Wiki;

/// <summary>
/// Searches the guides, the cited fault codes of the chosen car and the sensor words, all on this PC. What the open
/// recording shows as a fault or borderline comes first, then what it has data about.
/// </summary>
public static class DiagnosisWikiSearch
{
    /// <summary>The recording shows a fault, a finding or a code about it.</summary>
    private const int Flagged = 2;

    /// <summary>The recording holds values about it.</summary>
    private const int Read = 1;

    public static ImmutableArray<WikiSearchResult> Search(
        string query, DiagnosticInvestigationReport? report, CarKnowledge knowledge, BaselineComparisonResult? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(knowledge);
        string[] words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var flaggedTopics = new HashSet<string>(StringComparer.Ordinal);
        var signals = new HashSet<string>(StringComparer.Ordinal);
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rules = new HashSet<string>(StringComparer.Ordinal);
        if (report is not null)
        {
            flaggedTopics.UnionWith(SchematicDiagramBuilder.Build(report, baseline, knowledge)
                .SelectMany(static d => d.Nodes)
                .Where(static n => n.State is SchematicNodeState.Fault or SchematicNodeState.Borderline)
                .Select(static n => n.WikiTopicId)
                .Where(static id => id != "bus-health"));
            if (SpreadsOverModules(report))
            {
                flaggedTopics.Add("bus-health");
            }

            if (!report.DecodedMeasurements.IsDefaultOrEmpty)
            {
                signals.UnionWith(report.DecodedMeasurements.Where(static m => m.Validity == SampleValidity.Valid).Select(static m => m.SignalId));
            }

            signals.UnionWith((report.DerivedSignals?.Samples ?? []).Where(static s => s.IsAssessed).Select(static s => s.SignalId));
            if (!report.ReportedDtcs.IsDefaultOrEmpty)
            {
                codes.UnionWith(report.ReportedDtcs.Where(static c => c.StatusCategory != DtcStatusCategory.ManualEntry).Select(static c => c.BaseCode));
            }

            rules.UnionWith((report.ProductionRules?.Findings ?? []).Select(static f => f.RuleId));
            if (!report.FreezeFrameAssociations.IsDefaultOrEmpty)
            {
                flaggedTopics.Add("freeze-frame");
            }
        }

        var found = new List<(WikiSearchResult Result, bool InTitle, int Group)>();
        void Offer(WikiSearchResult result, int group, params string?[] body)
        {
            string head = $"{result.Id} {result.Title} {result.Subtitle}";
            bool inTitle = words.All(w => head.Contains(w, StringComparison.OrdinalIgnoreCase));
            if (inTitle || words.All(w => head.Contains(w, StringComparison.OrdinalIgnoreCase)
                    || body.Any(text => text?.Contains(w, StringComparison.OrdinalIgnoreCase) == true)))
            {
                found.Add((result, inTitle, group));
            }
        }

        // A code also finds the guide of the part it is about, although the guide does not print it.
        ILookup<string, string> codesOfTopics = words.Select(static w => w.ToUpperInvariant())
            .SelectMany(static code => AllParts().Where(p => p.Covers(code)).Select(p => (p.WikiTopicId, code)))
            .ToLookup(static x => x.WikiTopicId, static x => x.code, StringComparer.Ordinal);
        foreach (WikiTopic topic in DiagnosisWikiCatalog.All)
        {
            int score = flaggedTopics.Contains(topic.TopicId) || topic.RelatedRuleIds.Any(rules.Contains) ? Flagged
                : topic.RelatedSignalIds.Any(signals.Contains) && topic.TopicId is not ("baselines" or "data-origin") ? Read : 0;
            Offer(new(topic.TopicId, topic.Title, topic.Subtitle, score, Topic: topic), 0,
                [string.Join(' ', codesOfTopics[topic.TopicId]), topic.PlainPhysics, .. topic.WhatMimicsIt, .. topic.WhatProvesIt, .. topic.CheckSteps.Select(static s => s.Action)]);
        }

        CarKnowledge[] sources = ReferenceEquals(knowledge, CarKnowledge.General) ? [knowledge] : [knowledge, CarKnowledge.General];
        foreach (DiagnosticKnowledgeEntry fault in sources.SelectMany(static k => k.Faults).DistinctBy(static f => f.Code, StringComparer.OrdinalIgnoreCase))
        {
            Offer(new(fault.Code, $"{fault.Code}: {fault.Title}", "Fault code", codes.Contains(fault.Code) ? Flagged : 0, Fault: fault), 1,
                [fault.Summary, .. fault.PotentialCauses, .. fault.RelatedComponents]);
        }

        foreach (SensorInfo sensor in sources.SelectMany(static k => k.Sensors).DistinctBy(static s => s.SignalId, StringComparer.Ordinal))
        {
            Offer(new(sensor.SignalId, sensor.Name, $"Sensor · {sensor.Group}", signals.Contains(sensor.SignalId) ? Read : 0, Sensor: sensor), 2,
                sensor.Meaning, sensor.WhyItMatters);
        }

        return
        [
            .. found.OrderByDescending(static f => f.Result.Score)
                .ThenByDescending(static f => f.InTitle)
                .ThenBy(static f => f.Group)
                .ThenBy(static f => f.Result.Title, StringComparer.OrdinalIgnoreCase)
                .Select(static f => f.Result),
        ];
    }

    // One module with a code of its own is not a matter of the network.
    private static bool SpreadsOverModules(DiagnosticInvestigationReport report)
    {
        SystemHealthMatrix health = SystemHealthMatrixBuilder.Build(report);
        return !health.Links.IsEmpty || health.Rows.Any(static r => r.DroppedOut) || health.Rows.Count(static r => !r.Codes.IsEmpty) > 1;
    }

    private static IEnumerable<SchematicPart> AllParts() =>
    [
        .. SchematicParts.AirAndFuel(cylinders: 6, secondBank: true), .. SchematicParts.Exhaust(secondBank: true),
        .. SchematicParts.Cooling(), .. SchematicParts.Power(),
    ];
}
