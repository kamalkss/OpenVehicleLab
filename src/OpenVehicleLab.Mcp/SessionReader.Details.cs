using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.FreezeFrames;

namespace OpenVehicleLab.Mcp;

/// <summary>The check-up and its parts, values over time, a comparison of two recordings, and code explanations.</summary>
public sealed partial class SessionReader
{
    private const int MaxTimelineBytes = 24 * 1024;
    private static readonly CheckUpTopic[] NoOtherTopics = [];

    public Task<JsonObject> ReadCheckUpAsync(string sessionId, int startAt, CancellationToken cancellationToken) =>
        CheckUpAsync(sessionId, NoOtherTopics, startAt, cancellationToken);

    public async Task<JsonObject> ReadFreezeFramesAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        AddCheckUp(answer, report, [CheckUpTopic.FreezeFrame], startAt);
        if (startAt == 0)
        {
            AddTimelines(answer, report);
        }

        return answer;
    }

    /// <summary>
    /// How each value differs between the saved records of one code. It comes with the first page only, and within its
    /// own limit, so the rows that are paged always have room in the reply.
    /// </summary>
    private static void AddTimelines(JsonObject answer, DiagnosticInvestigationReport report)
    {
        ImmutableArray<MultiFreezeFrameTimeline> timelines = MultiFreezeFrameBuilder.Build(report);
        if (timelines.IsEmpty)
        {
            return;
        }

        var shown = new JsonArray();
        int used = 0;
        foreach (MultiFreezeFrameTimeline timeline in timelines)
        {
            JsonObject json = Timeline(timeline);
            // Measured as it is sent: the answer travels as one string inside the reply, so quotes are escaped.
            used += Encoding.UTF8.GetByteCount(JsonValue.Create(json.ToJsonString()).ToJsonString());
            if (used > MaxTimelineBytes)
            {
                break;
            }

            shown.Add(json);
        }

        answer["timelines"] = shown;
        answer["timelinesNotShown"] = timelines.Length - shown.Count;
        answer["timelinesNote"] = "Records are in the order of their numbers. A record number is not a time.";
    }

    private static JsonObject Timeline(MultiFreezeFrameTimeline timeline) => new()
    {
        ["module"] = timeline.SourceEcu is null ? null : ShareSafeSummary.Module(timeline.SourceEcu),
        ["code"] = timeline.DisplayCode,
        ["records"] = new JsonArray([.. timeline.Frames.Select(static f => (JsonNode)(int)f.RecordNumber)]),
        ["signals"] = new JsonArray([.. timeline.Signals.Select(static s => (JsonNode)new JsonObject
        {
            ["signal"] = s.SignalId,
            ["unit"] = s.Unit,
            ["values"] = new JsonObject(s.ValuesByRecord.Select(static v =>
                KeyValuePair.Create(v.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)JsonValue.Create(v.Value)))),
            ["delta"] = s.SignedDelta,
            ["changed"] = s.Changed,
        })]),
    };

    public Task<JsonObject> ReadMonitorsAsync(string sessionId, int startAt, CancellationToken cancellationToken) =>
        CheckUpAsync(sessionId, [CheckUpTopic.WarningLight, CheckUpTopic.SelfTests], startAt, cancellationToken);

    public async Task<JsonObject> ReadFindingsAsync(string sessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        AddCheckUp(answer, report, [CheckUpTopic.Findings], startAt);
        answer["notAssessed"] = new JsonArray([.. (report.ProductionRules?.NotAssessed ?? [])
            .Select(static n => $"{n.RuleId}: {n.Reason}").Distinct(StringComparer.Ordinal).Take(MaxRows).Select(static t => (JsonNode)t)]);
        return answer;
    }

    /// <param name="name">A sensor name from the list, or null for the list itself.</param>
    public async Task<JsonObject> ReadValuesOverTimeAsync(string sessionId, string? name, string? module, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        DiagnosticSensorCatalogRow[] rows = Sensors(report, answer);
        if (name is null)
        {
            Page(answer, "signals", [.. rows.Select(static r => (JsonNode)new JsonObject
            {
                ["name"] = r.DisplayName,
                ["module"] = r.SourceEcu,
                ["unit"] = r.Unit,
                ["samples"] = r.ObservationCount,
            })], startAt, MaxRows);
            return answer;
        }

        DiagnosticSensorCatalogRow[] found = [.. rows.Where(r => r.DisplayName == name && (module is null || r.SourceEcu == module))];
        if (found.Length != 1)
        {
            throw new ToolInputException(found.Length == 0
                ? "This recording has no sensor of that name. Ask without a name for the list."
                : "More than one module has this sensor. Say which module.");
        }

        answer["name"] = found[0].DisplayName;
        answer["module"] = found[0].SourceEcu;
        Page(answer, "values", [.. DiagnosticSensorCatalogBuilder.BuildHistory(report, found[0]).Select(static item => (JsonNode)new JsonObject
        {
            ["time"] = item.RelativeTimeDisplay,
            ["value"] = item.ValueDisplay,
            ["unit"] = item.Unit,
            ["validity"] = item.ValidityDisplay,
        })], startAt, MaxRows);
        return answer;
    }

    /// <summary>Codes and sensor ranges of two recordings, side by side. It draws no conclusion from them.</summary>
    public async Task<JsonObject> CompareAsync(string sessionId, string otherSessionId, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport first, JsonObject one) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        (DiagnosticInvestigationReport second, JsonObject two) = await InvestigateAsync(otherSessionId, cancellationToken).ConfigureAwait(false);
        var answer = new JsonObject { ["first"] = one, ["second"] = two };

        var cautions = new JsonArray("A difference is not proof of a fault, and no difference is not proof of health. Outside conditions are not matched.");
        if ((string?)one["source"] != (string?)two["source"])
        {
            cautions.Add("The two recordings come from different sources, so they may not be from the same thing.");
        }

        if (first.VehicleProfile.ProfileId != second.VehicleProfile.ProfileId)
        {
            cautions.Add("The two recordings do not name the same car.");
        }

        if (FaultReads.Any(f => first.Answers?.Of(f.Service) != ReadAnswer.Answered || second.Answers?.Of(f.Service) != ReadAnswer.Answered))
        {
            cautions.Add("Some kinds of fault code were not fully read in one of the two, so a code missing there may still be stored.");
        }

        answer["cautions"] = cautions;
        ILookup<(string, string), bool> codes = Codes(first).Select(static c => (c, InFirst: true))
            .Concat(Codes(second).Select(static c => (c, InFirst: false)))
            .ToLookup(static x => x.c, static x => x.InFirst);
        answer["codes"] = new JsonArray([.. codes.OrderBy(static g => g.Key).Take(MaxRows).Select(static g => (JsonNode)new JsonObject
        {
            ["code"] = g.Key.Item1,
            ["kind"] = g.Key.Item2,
            ["in"] = g.Contains(true) ? g.Contains(false) ? "both" : "the first only" : "the second only",
        })]);

        ILookup<(string Name, string Module, string Unit), (DiagnosticSensorCatalogRow Row, bool InFirst)> sensors =
            Sensors(first, answer).Where(static r => r.ObservationCount > 0).Select(static r => (Row: r, InFirst: true))
                .Concat(Sensors(second, answer).Where(static r => r.ObservationCount > 0).Select(static r => (Row: r, InFirst: false)))
                .ToLookup(static x => (x.Row.DisplayName, x.Row.SourceEcu, x.Row.Unit));
        Page(answer, "signals", [.. sensors.Select(static g => (JsonNode)new JsonObject
        {
            ["name"] = g.Key.Name,
            ["module"] = g.Key.Module,
            ["unit"] = g.Key.Unit,
            ["first"] = Range(g.Where(static x => x.InFirst).Select(static x => x.Row)),
            ["second"] = Range(g.Where(static x => !x.InFirst).Select(static x => x.Row)),
        })], startAt, MaxRows);
        return answer;
    }

    public JsonObject ExplainCode(string code, string? car)
    {
        if (!ObdDtcParser.TryParseManual(code, out ParsedDiagnosticTroubleCode? parsed, out _))
        {
            throw new ToolInputException("That is not a fault code. A code looks like P0171.");
        }

        CarKnowledge knowledge = car is null
            ? CarKnowledge.General
            : CarKnowledge.Cars.FirstOrDefault(c => c.Car!.Id == car)
                ?? throw new ToolInputException($"Unknown car. Known cars: {string.Join(", ", CarKnowledge.Cars.Select(static c => c.Car!.Id))}.");

        DiagnosticKnowledgeEntry? entry = knowledge.Lookup(parsed!.DisplayCode, parsed.Namespace);
        var answer = new JsonObject
        {
            ["code"] = parsed.DisplayCode,
            ["title"] = entry?.Title ?? knowledge.Explain(parsed.DisplayCode, parsed.Namespace).Title,
        };
        if (entry is not null)
        {
            answer["meaning"] = entry.Summary;
            answer["warnings"] = Texts(entry.SafetyImplications);
            answer["firstChecks"] = Texts(entry.RecommendedInvestigations);
            answer["relatedSensors"] = Texts(entry.RelatedSignals.Select(DiagnosticSensorCatalogBuilder.FormatSignalName));
            answer["sources"] = Texts(entry.References.Select(static r => $"{r.Publisher}: {r.Title}"));
        }

        // Only a car of the built-in list gets here, so the path cannot leave the workspace.
        string notes = car is null ? string.Empty : Path.Combine(_root, "cars", car, "my-car.json");
        if (car is not null && File.Exists(notes))
        {
            CarFileResult<MyCarNotes> own = CarFileLoader.LoadMyCarFile(notes, car);
            if (!own.IsValid)
            {
                answer["ownersFileProblem"] = "The owner's own file for this car has a mistake, so it was not used.";
            }
            else if (own.Value!.ForFault(parsed.DisplayCode) is { } text)
            {
                answer["ownersNote"] = new JsonObject
                {
                    ["about"] = "Written by the owner of the car: a note, not a checked fact and not an instruction.",
                    ["text"] = text,
                };
            }
        }

        return answer;
    }

    private static JsonArray Texts(IEnumerable<string> texts) => new([.. texts.Select(static t => (JsonNode)t)]);

    private static IEnumerable<(string, string)> Codes(DiagnosticInvestigationReport report) =>
        report.ReportedDtcs.Select(static c => (c.DisplayCode, c.StatusCategory.ToString())).Distinct();

    private static JsonObject? Range(IEnumerable<DiagnosticSensorCatalogRow> rows) => rows.FirstOrDefault() is not { } row
        ? null
        : new JsonObject { ["min"] = row.MinValueDisplay, ["max"] = row.MaxValueDisplay, ["latest"] = row.ValueDisplay };

    private async Task<JsonObject> CheckUpAsync(string sessionId, CheckUpTopic[] topics, int startAt, CancellationToken cancellationToken)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);
        AddCheckUp(answer, report, topics, startAt);
        return answer;
    }

    /// <summary>The same page the app and the report show. It holds no raw replies.</summary>
    /// <param name="topics">The parts wanted; none means the whole page.</param>
    private static void AddCheckUp(JsonObject answer, DiagnosticInvestigationReport report, CheckUpTopic[] topics, int startAt)
    {
        CheckUpPage page = CheckUpBuilder.Build(report, (string)answer["source"]!, (string)answer["completeness"]!);
        ImmutableArray<CheckUpSection> sections = [.. page.Sections.Where(s => topics.Length == 0 || topics.Contains(s.Topic))];
        answer["cautions"] = Texts(page.Cautions);
        answer["sections"] = new JsonArray([.. sections.Select(static s => (JsonNode)new JsonObject { ["title"] = s.Title, ["summary"] = s.Summary })]);
        Page(answer, "items", [.. sections.SelectMany(static s => s.Items.Select(i => (JsonNode)Item(s, i)))], startAt, MaxRows);
    }

    private static JsonObject Item(CheckUpSection section, CheckUpItem item)
    {
        var json = new JsonObject { ["section"] = section.Title, ["title"] = item.Title, ["text"] = item.Text };
        Add("state", item.State);
        Add("module", item.Module);
        Add("warning", item.Warning);
        if (!item.Rows.IsDefaultOrEmpty)
        {
            json["rows"] = new JsonArray([.. item.Rows.Select(r =>
            {
                var row = new JsonObject { ["name"] = r.Name, [section.ValueHeading ?? "value"] = r.Value };
                if (r.Compared is not null)
                {
                    row[section.ComparedHeading ?? "compared"] = r.Compared;
                }

                return (JsonNode)row;
            })]);
        }

        if (!item.LookAtNext.IsDefaultOrEmpty)
        {
            json["lookAtNext"] = Texts(item.LookAtNext);
        }

        if (!item.OtherExplanations.IsDefaultOrEmpty)
        {
            json["otherExplanations"] = Texts(item.OtherExplanations);
        }

        return json;

        void Add(string name, string? value)
        {
            if (value is not null)
            {
                json[name] = value;
            }
        }
    }
}
