using System.Text.Json.Nodes;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Mcp;

/// <summary>Turns finished recordings into small JSON answers. It only ever reads.</summary>
public sealed partial class SessionReader
{
    private const int MaxSessions = 100;
    private const int MaxRows = 300;

    private static readonly (byte Service, string Name)[] FaultReads = [(0x03, "stored"), (0x07, "pending"), (0x0A, "permanent")];

    private readonly string _root;
    private readonly SqliteSessionStore _store;

    private readonly bool _includeModuleIdentity;

    /// <param name="includeModuleIdentity">Whether calibration identifiers and module names may be returned.</param>
    public SessionReader(string workspaceRoot, bool includeModuleIdentity = false)
    {
        _includeModuleIdentity = includeModuleIdentity;
        _root = WorkspacePaths.ValidateWorkspaceRoot(workspaceRoot);
        _store = new SqliteSessionStore(_root);
    }

    public async Task<JsonObject> ListSessionsAsync(CancellationToken cancellationToken, int startAt = 0)
    {
        string sessionsDirectory = Path.Combine(_root, "sessions");
        string[] ids = Directory.Exists(sessionsDirectory)
            ? [.. Directory.EnumerateDirectories(sessionsDirectory)
                .Where(static d => File.Exists(Path.Combine(d, WorkspacePaths.DatabaseFileName)))
                .OrderByDescending(Directory.GetCreationTimeUtc)
                .Select(static d => Path.GetFileName(d))]
            : [];

        var sessions = new JsonArray();
        foreach (string id in ids.Skip(startAt).Take(MaxSessions))
        {
            try
            {
                var info = await _store.InspectAsync(id, cancellationToken).ConfigureAwait(false);
                sessions.Add(new JsonObject
                {
                    ["sessionId"] = id,
                    ["createdUtc"] = info.CreatedUtc.ToString("O"),
                    ["source"] = ShareSafeSummary.DescribeSource(info.Provenance),
                    ["state"] = info.RuntimeState.ToString(),
                    ["completeness"] = info.Completeness.ToString(),
                });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
            {
                sessions.Add(new JsonObject { ["sessionId"] = id, ["state"] = "Unreadable" });
            }
        }

        var answer = new JsonObject { ["sessions"] = sessions };
        CountNotShown(answer, ids.Length - startAt - sessions.Count, startAt);
        return answer;
    }

    public async Task<JsonObject> ReadFaultsAsync(string sessionId, CancellationToken cancellationToken, int startAt = 0)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);

        var codes = new JsonArray();
        var distinct = report.ReportedDtcs
            .Select(static c => (c.DisplayCode, c.StatusCategory, c.Namespace, c.ReportingEcu, c.FailureTypeDescription))
            .Distinct()
            .ToArray();
        foreach (var code in distinct.Skip(startAt).Take(MaxRows))
        {
            FaultExplanation explanation = CarKnowledge.For(report.VehicleProfile).Explain(code.DisplayCode, code.Namespace);
            codes.Add(new JsonObject
            {
                ["code"] = code.DisplayCode,
                ["kind"] = code.StatusCategory.ToString(),
                ["module"] = code.ReportingEcu,
                ["title"] = explanation.Title,
                ["source"] = explanation.Source,
                ["failureType"] = code.FailureTypeDescription,
                ["infCodes"] = new JsonArray([.. report.DtcRecords
                    .Where(r => r.DisplayCode == code.DisplayCode && r.SourceEcu == code.ReportingEcu && r.InfCode is not null)
                    .Select(static r => r.InfCode!).Distinct().Select(static inf => (JsonNode)inf)]),
            });
        }

        var reads = new JsonObject();
        foreach ((byte service, string name) in FaultReads)
        {
            reads[name] = report.Answers?.Of(service) switch
            {
                null or ReadAnswer.NotAsked => "not asked",
                ReadAnswer.Answered => "read",
                _ => "not fully read",
            };
        }

        answer["codes"] = codes;
        CountNotShown(answer, distinct.Length - startAt - codes.Count, startAt);
        answer["whatWasRead"] = reads;
        answer["warning"] = "An empty list means no codes only for the kinds marked 'read', and only for the modules that answered. " +
            "It never means the car is healthy.";
        return answer;
    }

    public async Task<JsonObject> ReadSensorsAsync(string sessionId, CancellationToken cancellationToken, int startAt = 0)
    {
        (DiagnosticInvestigationReport report, JsonObject answer) = await InvestigateAsync(sessionId, cancellationToken).ConfigureAwait(false);

        DiagnosticSensorCatalogRow[] rows = Sensors(report, answer);
        var sensors = new JsonArray();
        foreach (DiagnosticSensorCatalogRow row in rows.Skip(startAt).Take(MaxRows))
        {
            sensors.Add(new JsonObject
            {
                ["name"] = row.DisplayName,
                ["module"] = row.SourceEcu,
                ["latest"] = row.ValueDisplay,
                ["min"] = row.MinValueDisplay,
                ["max"] = row.MaxValueDisplay,
                ["unit"] = row.Unit,
                ["samples"] = row.ObservationCount,
                ["availability"] = row.AvailabilityDisplay,
                ["validity"] = row.ValidityDisplay,
            });
        }

        answer["sensors"] = sensors;
        CountNotShown(answer, rows.Length - startAt - sensors.Count, startAt);
        return answer;
    }

    /// <summary>CAR-73: what identifies a module's software stays on this PC unless the owner switched it on.</summary>
    private DiagnosticSensorCatalogRow[] Sensors(DiagnosticInvestigationReport report, JsonObject answer)
    {
        DiagnosticSensorCatalogRow[] rows = [.. DiagnosticSensorCatalogBuilder.Build(report)];
        if (!_includeModuleIdentity && rows.Any(IsModuleIdentity))
        {
            rows = [.. rows.Where(static r => !IsModuleIdentity(r))];
            answer["leftOut"] = "Module identity (calibration identifier, check number, module name) is left out. " +
                "The owner can include it with --include-module-identity.";
        }

        return rows;
    }

    private static bool IsModuleIdentity(DiagnosticSensorCatalogRow row) => row.ServiceId == 0x09 && row.ObservationCount > 0;

    private async Task<(DiagnosticInvestigationReport, JsonObject)> InvestigateAsync(string sessionId, CancellationToken cancellationToken)
    {
        await using ICommittedEvidenceReader reader = await _store
            .OpenTerminalSnapshotAsync(WorkspacePaths.ValidateSessionId(sessionId), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        DiagnosticInvestigationReport report = await DiagnosticSessionReplay
            .InvestigateSessionAsync(reader, cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var answer = new JsonObject
        {
            ["sessionId"] = sessionId,
            ["source"] = ShareSafeSummary.DescribeSource(reader.Header.Provenance),
            ["completeness"] = reader.Header.Completeness.ToString(),
            ["outcome"] = reader.Header.OperationalOutcome.ToString(),
            ["partialAnalysis"] = report.IsPartialAnalysis,
        };
        return (report, answer);
    }

    private static void Page(JsonObject answer, string name, JsonNode[] all, int startAt, int limit)
    {
        JsonNode[] rows = [.. all.Skip(startAt).Take(limit)];
        answer[name] = new JsonArray(rows);
        CountNotShown(answer, all.Length - startAt - rows.Length, startAt);
    }

    /// <param name="missing">Rows after the ones given.</param>
    private static void CountNotShown(JsonObject answer, int missing, int startAt)
    {
        answer["startAt"] = startAt;
        answer["notShown"] = Math.Max(0, missing);
        if (missing > 0)
        {
            answer["truncated"] = true;
        }
    }
}
