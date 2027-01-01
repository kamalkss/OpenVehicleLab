using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Diagnostics.Topology;

namespace OpenVehicleLab.Core.Diagnostics.HealthCheck;

/// <summary>
/// The full-system table of a recording: each module's codes, findings and silences. A module whose fault code lists
/// were not answered is "not asked", never "no faults".
/// </summary>
public static class SystemHealthMatrixBuilder
{
    private const string Notice =
        "Only modules heard in this recording are listed. A module that was never asked is not here, and nothing is known about it.";

    /// <summary>The replies that hold a list of fault codes, by how they begin.</summary>
    private static readonly (string Begins, string List)[] CodeLists =
    [
        ("43", "stored"), ("47", "pending"), ("4A", "permanent"),
        ("5902", "by status"), ("590A", "supported"), ("5942", "emissions"), ("5955", "permanent emissions"),
        ("58", "KWP by status"),
    ];

    public static SystemHealthMatrix Build(DiagnosticInvestigationReport report, BaselineComparisonResult? baseline = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        SystemHealthRow[] rows = [.. BusTopologyBuilder.Build(report).Modules.Select(module => Row(report, baseline, module))];
        return new SystemHealthMatrix([.. rows], Links(report, rows), Notice);
    }

    private static SystemHealthRow Row(DiagnosticInvestigationReport report, BaselineComparisonResult? baseline, BusModuleNode module)
    {
        string[] codes =
        [
            .. report.ReportedDtcs.Where(c => Same(c.ReportingEcu, module.ModuleId))
                .Select(c => WithDetail(report, c, module.ModuleId)).Distinct(StringComparer.Ordinal),
        ];
        string[] findings =
        [
            .. (report.ProductionRules?.Findings ?? []).Where(f => Same(f.SourceEcu, module.ModuleId)).Select(static f => f.Title),
            .. (baseline?.Comparisons ?? [])
                .Where(c => c.Assessment == DriftAssessment.OutsideBaselineBand && Same(c.SourceEcu, module.ModuleId))
                .Select(static c => $"Outside earlier recordings: {DiagnosticSensorCatalogBuilder.FormatSignalName(c.SignalId)}"),
        ];
        string[] asked =
        [
            .. CodeLists.Where(list => report.ObservedRawResponses.Any(r =>
                    r.PayloadKind == ObdRawPayloadKind.CompleteApplicationPayload && Same(r.SourceEcu, module.ModuleId)
                    && r.RawHex.StartsWith(list.Begins, StringComparison.OrdinalIgnoreCase)))
                .Select(static list => list.List),
        ];
        findings = [.. findings.Distinct(StringComparer.Ordinal)];

        SystemHealthStatus status = codes.Length > 0 ? SystemHealthStatus.FaultsPresent
            : module.IntermittentDropoutDetected ? SystemHealthStatus.DroppedOut
            : findings.Length > 0 ? SystemHealthStatus.BorderlineOrFindings
            : asked.Length > 0 ? SystemHealthStatus.NoFaultsObserved
            : SystemHealthStatus.NotAsked;
        string summary = status switch
        {
            SystemHealthStatus.FaultsPresent => $"Reports {string.Join(", ", codes)}."
                + (module.IntermittentDropoutDetected ? " It also stopped answering." : string.Empty),
            SystemHealthStatus.DroppedOut => "It answered, then stopped answering while the questions went on.",
            SystemHealthStatus.BorderlineOrFindings => $"To look at: {string.Join("; ", findings)}.",
            SystemHealthStatus.NoFaultsObserved => $"No faults observed in the lists it answered: {string.Join(", ", asked)}.",
            _ => "It was heard, but no list of its fault codes was read.",
        };
        return new SystemHealthRow(module.ModuleId, module.Role, status, [.. codes], [.. findings], summary, module.IntermittentDropoutDetected);
    }

    private static string WithDetail(DiagnosticInvestigationReport report, ParsedDiagnosticTroubleCode code, string module)
    {
        string[] details =
        [
            .. (report.DtcRecords.IsDefault ? [] : report.DtcRecords)
                .Where(r => r.InfCode is not null && r.DisplayCode == code.DisplayCode && Same(r.SourceEcu, module))
                .Select(static r => r.InfCode!).Distinct(StringComparer.Ordinal),
        ];
        return details.Length == 0 ? code.DisplayCode : $"{code.DisplayCode} (INF {string.Join(", ", details)})";
    }

    private static ImmutableArray<CrossEcuFaultLink> Links(DiagnosticInvestigationReport report, SystemHealthRow[] rows)
    {
        var links = ImmutableArray.CreateBuilder<CrossEcuFaultLink>();
        ParsedDiagnosticTroubleCode[] named = [.. report.ReportedDtcs.Where(static c => !string.IsNullOrWhiteSpace(c.ReportingEcu))];

        // C1201 means "engine system fault" in Toyota and Lexus brake modules; an unnamed make may be one.
        string? maker = report.VehicleProfile.Manufacturer;
        bool otherMake = maker is not null && !maker.Equals("unknown", StringComparison.OrdinalIgnoreCase)
            && !maker.Equals("Toyota", StringComparison.OrdinalIgnoreCase) && !maker.Equals("Lexus", StringComparison.OrdinalIgnoreCase)
            && CarBrandFamilies.FromManufacturer(maker) != CarBrandFamily.ToyotaLexus;
        ParsedDiagnosticTroubleCode[] engine =
        [
            .. named.Where(static c => IsEngine(c.ReportingEcu!) && c.DisplayCode.StartsWith('P')
                && c.StatusCategory is DtcStatusCategory.Stored or DtcStatusCategory.Pending),
        ];
        if (!otherMake && engine.Length > 0)
        {
            foreach (ParsedDiagnosticTroubleCode code in named.Where(static c => c.BaseCode == "C1201" && !IsEngine(c.ReportingEcu!))
                .DistinctBy(static c => c.ReportingEcu))
            {
                string causes = string.Join(", ", engine.Select(static c => c.DisplayCode).Distinct(StringComparer.Ordinal));
                links.Add(new CrossEcuFaultLink(code.ReportingEcu!, "C1201", engine[0].ReportingEcu!,
                    $"C1201 is likely secondary, passed on from the engine module's {causes}; investigate the engine first."));
            }
        }

        ProductionDiagnosticFinding[] supply = [.. (report.ProductionRules?.Findings ?? []).Where(static f => f.RuleId == "R8")];
        foreach (ParsedDiagnosticTroubleCode code in named.Where(static c => IsLostCommunication(c.BaseCode))
            .DistinctBy(static c => (c.ReportingEcu, c.BaseCode)))
        {
            foreach (SystemHealthRow silent in rows.Where(r => r.DroppedOut && !Same(r.ModuleId, code.ReportingEcu)))
            {
                links.Add(new CrossEcuFaultLink(code.ReportingEcu!, code.BaseCode, silent.ModuleId,
                    $"{code.BaseCode} is a lost-communication code, and {Name(silent.ModuleId)} stopped answering here. Check its power and wiring."));
            }

            foreach (string module in supply.Select(static f => f.SourceEcu).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                links.Add(new CrossEcuFaultLink(code.ReportingEcu!, code.BaseCode, module,
                    $"{code.BaseCode} is a lost-communication code, and the supply voltage seen by {Name(module)} was noted. Check the supply first."));
            }
        }

        return links.ToImmutable();
    }

    private static string Name(string module) => PlainWords.Module(module) ?? "a module";

    private static bool IsEngine(string module) => Same(module, "7E8") || Same(module, "18DAF110");

    private static bool IsLostCommunication(string code) =>
        code.Length == 5 && code[0] == 'U'
        && int.TryParse(code.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number is >= 100 and <= 155;

    private static bool Same(string? ecu, string? module) => string.Equals(ecu?.Trim(), module?.Trim(), StringComparison.OrdinalIgnoreCase);
}
