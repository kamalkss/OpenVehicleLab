using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Diagnostics.HealthCheck;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Diagnostics.Topology;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>
/// The four system pictures of a recording. The same input gives the same output. A part is never called good: without a
/// finding it is only "observed", and without anything about it, it is "not read".
/// </summary>
public static class SchematicDiagramBuilder
{
    private const double CardWidth = 190;
    private const double CardHeight = 92;
    private const double CellWidth = 244;
    private const double CellHeight = 134;
    private const double Margin = 16;
    private const byte FirstCylinderMonitor = 0xA2;
    private const byte LastCylinderMonitor = 0xAD;
    private const int ModulesInARow = 4;

    public static ImmutableArray<SchematicDiagram> Build(
        DiagnosticInvestigationReport report, BaselineComparisonResult? baseline = null, CarKnowledge? knowledge = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        knowledge ??= CarKnowledge.For(report.VehicleProfile);
        var evidence = new SchematicEvidence(report, baseline);
        int cylinders = Cylinders(evidence, knowledge);
        bool secondBank = cylinders is SchematicParts.UnknownCylinders or >= 8 || HasSecondBank(evidence);

        SchematicPart[] air = [.. SchematicParts.AirAndFuel(cylinders, secondBank)];
        string banks = cylinders switch
        {
            SchematicParts.UnknownCylinders => "Number of cylinders not known",
            6 when secondBank => $"{Number(cylinders)} cylinders: Bank 1 [1, 3, 5] and Bank 2 [2, 4, 6] (common V6 numbering, not checked for this engine)",
            _ => $"{Number(cylinders)} cylinders",
        };
        return
        [
            Diagram(SchematicSystemKind.AirFuelAndCylinders, "Air, fuel and cylinders", banks,
                Nodes(air, evidence, knowledge), AirEdges(air)),
            System(SchematicSystemKind.ExhaustAndCatalysts, "Exhaust and catalysts", "Sensors before and after each catalytic converter",
                [.. SchematicParts.Exhaust(secondBank)], evidence, knowledge,
                [.. Flow(1), .. Flow(2)]),
            System(SchematicSystemKind.CoolingAndThermostat, "Cooling and thermostat", "Coolant and the air temperatures around it",
                [.. SchematicParts.Cooling()], evidence, knowledge,
                [("cool.engine", "cool.thermostat", "coolant"), ("cool.thermostat", "cool.radiator", "coolant"), ("cool.ambient", "cool.iat", "air")]),
            Power(report, baseline, evidence, knowledge),
        ];
    }

    private static int Cylinders(SchematicEvidence evidence, CarKnowledge knowledge)
    {
        if (int.TryParse(knowledge.Car?.Fact("cylinders"), NumberStyles.None, CultureInfo.InvariantCulture, out int fact) && fact is >= 2 and <= 12)
        {
            return fact;
        }

        int highest = evidence.Monitors.Where(static m => m.MonitorId is >= FirstCylinderMonitor and <= LastCylinderMonitor)
            .Select(static m => m.MonitorId - FirstCylinderMonitor + 1).DefaultIfEmpty(SchematicParts.UnknownCylinders).Max();
        return highest == 1 ? SchematicParts.UnknownCylinders : highest;
    }

    private static bool HasSecondBank(SchematicEvidence evidence)
    {
        SchematicPart[] parts =
        [
            .. SchematicParts.AirAndFuel(SchematicParts.UnknownCylinders, secondBank: true).Where(static p => p.NodeId == "air.trim2"),
            .. SchematicParts.Exhaust(secondBank: true).Where(static p => p.NodeId.EndsWith('2')),
        ];
        // A question without an answer does not show that a second bank exists.
        return parts.Any(p => evidence.Of(p.Signals).Any(static r => r.Value.HasValue)
            || evidence.Monitors.Any(m => p.Monitors.Contains(m.MonitorId))
            || evidence.Codes.Any(c => p.Covers(c.BaseCode))
            || evidence.OxygenSensors.Any(s => p.OxygenSensor == (s.ConventionalBank, s.ConventionalSensor)));
    }

    private static SchematicDiagram System(
        SchematicSystemKind kind, string title, string subtitle, SchematicPart[] parts, SchematicEvidence evidence,
        CarKnowledge knowledge, (string From, string To, string Label)[] edges) =>
        Diagram(kind, title, subtitle, Nodes(parts, evidence, knowledge), edges);

    private static (string From, string To, string Label)[] Flow(int bank) =>
    [
        ($"exhaust.af{Number(bank)}", $"exhaust.cat{Number(bank)}", "exhaust"),
        ($"exhaust.cat{Number(bank)}", $"exhaust.o2down{Number(bank)}", "exhaust"),
    ];

    private static (string From, string To, string Label)[] AirEdges(SchematicPart[] parts)
    {
        bool Has(string id) => parts.Any(p => p.NodeId == id);
        string upper = Has("air.cyl1") ? "air.cyl1" : "air.cylinders";
        bool banks = parts.Any(static p => p is { NodeId: "air.cyl2", Row: > 0 });
        string lower = banks ? "air.cyl2" : upper;
        return
        [
            ("air.maf", "air.throttle", "air"), ("air.map", "air.throttle", "air"), ("air.iat", "air.throttle", "air"),
            ("air.throttle", upper, "air"), ("air.rail", upper, "fuel"), ("air.trim1", banks ? "air.cyl3" : upper, "trim"),
            .. banks ? new[] { ("air.throttle", "air.cyl2", "air"), ("air.rail", "air.cyl2", "fuel") } : [],
            ("air.trim2", banks && Has("air.cyl6") ? "air.cyl6" : lower, "trim"),
        ];
    }

    private static SchematicDiagram Diagram(
        SchematicSystemKind kind, string title, string subtitle, ImmutableArray<SchematicNode> nodes,
        IEnumerable<(string From, string To, string Label)> edges)
    {
        var states = nodes.ToDictionary(static n => n.NodeId, static n => n.State, StringComparer.Ordinal);
        static bool Marked(SchematicNodeState state) => state is SchematicNodeState.Fault or SchematicNodeState.Borderline;
        int Count(SchematicNodeState state) => nodes.Count(n => n.State == state);

        return new SchematicDiagram(
            kind, title, subtitle,
            nodes.Max(static n => n.X + n.Width) + Margin,
            nodes.Max(static n => n.Y + n.Height) + Margin,
            nodes,
            [
                .. edges.Where(e => states.ContainsKey(e.From) && states.ContainsKey(e.To))
                    .Select(e => new SchematicEdge(e.From, e.To, e.Label, Marked(states[e.From]) || Marked(states[e.To]))),
            ],
            string.Create(CultureInfo.InvariantCulture,
                $"Fault or finding: {Count(SchematicNodeState.Fault)}. Borderline: {Count(SchematicNodeState.Borderline)}. Observed: {Count(SchematicNodeState.Observed)}. Missing or invalid: {Count(SchematicNodeState.MissingOrInvalid)}. Not read: {Count(SchematicNodeState.NotRead)}."));
    }

    private static ImmutableArray<SchematicNode> Nodes(SchematicPart[] parts, SchematicEvidence evidence, CarKnowledge knowledge)
    {
        // The records of each part, so that a finding lands on the part whose readings it used.
        var records = parts.ToDictionary(static p => p.NodeId, p => Records(p, evidence), StringComparer.Ordinal);
        var findings = parts.ToDictionary(static p => p.NodeId, static _ => new List<ProductionDiagnosticFinding>(), StringComparer.Ordinal);
        foreach (ProductionDiagnosticFinding finding in evidence.Findings)
        {
            SchematicPart[] named = [.. parts.Where(p => RulesOf(p).Contains(finding.RuleId))];
            SchematicPart[] touched =
                [.. named.Where(p => finding.EvidenceReferences.Any(r => r.AppendIndex is { } index && records[p.NodeId].Contains(index)))];
            // A rule about one part may use readings that no part shows. A rule about many parts never lands on all of them.
            if (touched.Length == 0 && !IsAboutManyParts(finding.RuleId))
            {
                touched = named;
            }

            foreach (SchematicPart part in touched.Where(p => finding.RuleId is not ("R12" or "R16") || HasMisfireCount(p, evidence)))
            {
                findings[part.NodeId].Add(finding);
            }
        }

        return [.. parts.Select(p => Node(p, findings[p.NodeId], evidence, knowledge))];
    }

    private static bool IsAboutManyParts(string rule) => rule is "R1" or "R2" || rule.StartsWith('U');

    private static IEnumerable<string> RulesOf(SchematicPart part) => part.Monitors.Length > 0 ? part.Rules.Concat(["R1", "R2"]) : part.Rules;

    private static HashSet<long> Records(SchematicPart part, SchematicEvidence evidence) =>
    [
        .. evidence.Of(part.Signals.Except(part.SharedSignals)).Select(static r => r.Record).OfType<long>(),
        .. MonitorsOf(part, evidence).Select(static m => m.EvidenceReference?.AppendIndex).OfType<long>(),
        .. OxygenOf(part, evidence).Select(static s => s.EvidenceReference?.AppendIndex).OfType<long>(),
    ];

    private static IEnumerable<ObdMonitorTestResult> MonitorsOf(SchematicPart part, SchematicEvidence evidence) =>
        evidence.Monitors.Where(m => part.Monitors.Contains(m.MonitorId));

    private static IEnumerable<ObdOxygenSensorReading> OxygenOf(SchematicPart part, SchematicEvidence evidence) =>
        evidence.OxygenSensors.Where(s => part.OxygenSensor == (s.ConventionalBank, s.ConventionalSensor) && s.ServiceId != 0x02);

    private static ObdMonitorTestResult[] Latest(IEnumerable<ObdMonitorTestResult> results) =>
        [.. results.GroupBy(static m => (m.SourceEcu, m.MonitorId, m.TestId)).Select(static g => g.Last())];

    private static bool HasMisfireCount(SchematicPart part, SchematicEvidence evidence) =>
        Latest(MonitorsOf(part, evidence)).Any(static m => m.TestId is 0x0B or 0x0C && m.RawTestValue > 0);

    private static SchematicNode Node(
        SchematicPart part, List<ProductionDiagnosticFinding> findings, SchematicEvidence evidence, CarKnowledge knowledge)
    {
        SchematicReading[] readings = [.. evidence.Of(part.Signals)];
        ObdMonitorTestResult[] monitors = Latest(MonitorsOf(part, evidence));
        ObdOxygenSensorReading[] oxygen = [.. OxygenOf(part, evidence)];
        string[] codes = [.. evidence.Codes.Where(c => part.Covers(c.BaseCode)).Select(static c => c.DisplayCode).Distinct(StringComparer.Ordinal)];
        string[] typed = [.. evidence.TypedCodes.Where(c => part.Covers(c.BaseCode)).Select(static c => c.DisplayCode).Distinct(StringComparer.Ordinal)];
        string[] drifted = [.. evidence.Drifted.Where(d => part.Signals.Contains(d.SignalId)).Select(static d => d.SignalId).Distinct(StringComparer.Ordinal)];

        bool severe = codes.Length > 0 || findings.Exists(static f => f.Confidence >= DiagnosticFindingConfidence.Medium || f.RuleId.StartsWith('U'));
        bool valid = readings.Any(static r => r.Value.HasValue)
            || monitors.Any(static m => !ObdSelfTestText.HasNotRun(m))
            || oxygen.Any(static s => s.VoltageVolts.HasValue || s.EquivalenceRatioLambda.HasValue);
        SchematicNodeState state = severe ? SchematicNodeState.Fault
            : findings.Count > 0 || drifted.Length > 0 ? SchematicNodeState.Borderline
            : valid ? SchematicNodeState.Observed
            : readings.Length > 0 || monitors.Length > 0 || oxygen.Length > 0 ? SchematicNodeState.MissingOrInvalid
            : SchematicNodeState.NotRead;

        string[] oxygenSignals = [.. oxygen.Select(static s => $"obd.o2_sensor_0x{s.ParameterId:X2}").Distinct(StringComparer.Ordinal)];
        ImmutableArray<string> signals = [.. part.Signals, .. oxygenSignals];
        string[] read = [.. readings.Select(static r => r.SignalId).Concat(oxygenSignals).Concat(monitors.Length > 0 ? part.Signals : []).Distinct(StringComparer.Ordinal)];
        string origin = string.Join(", ", (read.Length > 0 ? read : [.. signals]).Select(s => SchematicOriginWords.For(s, knowledge))
            .Distinct(StringComparer.Ordinal));

        return new SchematicNode(
            part.NodeId, part.Title, part.Subtitle,
            Margin + (part.Column * CellWidth), Margin + (part.Row * CellHeight), CardWidth, CardHeight,
            state, Summary(state, codes, typed, monitors, readings, oxygen), origin.Length > 0 ? origin : "Origin not stated",
            signals, [.. part.Rules], [.. codes], part.WikiTopicId,
            [
                .. codes.Select(static c => $"The car reports {c}."),
                .. typed.Select(static c => $"{c} was typed in by hand. The car did not report it here."),
                .. findings.Select(static f => $"{f.RuleId}: {f.Summary}"),
                .. drifted.Select(static s => $"Outside earlier recordings: {DiagnosticSensorCatalogBuilder.FormatSignalName(s)}."),
            ]);
    }

    private static string Summary(
        SchematicNodeState state, string[] codes, string[] typed, ObdMonitorTestResult[] monitors, SchematicReading[] readings, ObdOxygenSensorReading[] oxygen)
    {
        var parts = new List<string>();
        if (codes.Length > 0)
        {
            parts.Add($"Codes: {string.Join(", ", codes)}");
        }

        if (typed.Length > 0)
        {
            parts.Add($"Typed in, not read from the car: {string.Join(", ", typed)}");
        }

        ObdMonitorTestResult[] ran = [.. monitors.Where(static m => !ObdSelfTestText.HasNotRun(m))];
        parts.AddRange(ran.Where(static m => ObdSelfTestText.MisfireName(m) is not null)
            .Select(static m => $"{(m.TestId == 0x0B ? "10-drive average" : "This or last drive")}: {Number(m.RawTestValue)}"));
        if (ran.FirstOrDefault(static m => ObdSelfTestText.MisfireName(m) is null) is { } test)
        {
            parts.Add($"{ObdSelfTestText.Name(test)}: {ObdSelfTestText.Describe(test)}");
        }

        // The newest value of each module. Where more than one answered, each is named.
        SchematicReading[] newest =
        [
            .. readings.Where(static r => r.Value.HasValue).GroupBy(static r => (r.SignalId, r.Ecu)).Select(static g => g.Last()),
        ];
        string Named(SchematicReading r) => newest.Count(o => o.SignalId == r.SignalId) > 1 ? $" ({r.Ecu ?? "module not named"})" : string.Empty;
        string[] latest =
        [
            .. newest.Select(r =>
                $"{DiagnosticSensorCatalogBuilder.FormatSignalName(r.SignalId)}{Named(r)}: {r.Value!.Value.ToString("0.####", CultureInfo.InvariantCulture)} {r.Unit}".TrimEnd()),
        ];
        parts.AddRange(latest.Take(3));
        if (latest.Length > 3)
        {
            parts.Add($"{Number(latest.Length - 3)} more value(s)");
        }

        if (oxygen.Length > 0)
        {
            parts.Add($"{Number(oxygen.Length)} sensor reading(s)");
        }

        return parts.Count > 0 ? string.Join("; ", parts)
            : state == SchematicNodeState.NotRead ? "Not read in this recording." : "Recorded, but with no usable value.";
    }

    private static SchematicDiagram Power(
        DiagnosticInvestigationReport report, BaselineComparisonResult? baseline, SchematicEvidence evidence, CarKnowledge knowledge)
    {
        SchematicPart[] supply = [.. SchematicParts.Power()];
        ImmutableArray<SchematicNode> nodes = Nodes(supply, evidence, knowledge);
        SystemHealthMatrix health = SystemHealthMatrixBuilder.Build(report, baseline);
        var heard = BusTopologyBuilder.Build(report).Modules.ToDictionary(static m => m.ModuleId, StringComparer.Ordinal);

        SchematicNode[] modules =
        [
            .. health.Rows.Select((row, i) => Module(row, heard[row.ModuleId].PositiveReplies, i, health, evidence)),
        ];
        if (modules.Length == 0)
        {
            modules =
            [
                new SchematicNode("bus.modules", "Control modules", "No module was heard", Margin, Margin + CellHeight, CardWidth, CardHeight,
                    SchematicNodeState.NotRead, "Not read in this recording.", "What the module answered", [], [], [], "bus-health", []),
            ];
        }

        (string, string, string)[] edges =
        [
            ("bus.battery", "bus.alternator", "supply"),
            .. modules.Select(static m => ("bus.alternator", m.NodeId, "power and data")),
            .. health.Links.Where(static l => l.ModuleId != l.RelatedModuleId)
                .Select(static l => ($"bus.{l.RelatedModuleId}", $"bus.{l.ModuleId}", "possible link")),
        ];
        return Diagram(SchematicSystemKind.ChargingAndBus, "Charging and bus", "Supply voltage and the modules heard in this recording",
            [.. nodes, .. modules], edges);
    }

    private static SchematicNode Module(SystemHealthRow row, int answers, int index, SystemHealthMatrix health, SchematicEvidence evidence)
    {
        ProductionDiagnosticFinding[] findings =
            [.. evidence.Findings.Where(f => string.Equals(f.SourceEcu.Trim(), row.ModuleId, StringComparison.OrdinalIgnoreCase))];
        bool severe = !row.Codes.IsEmpty
            || findings.Any(static f => f.Confidence >= DiagnosticFindingConfidence.Medium || f.RuleId.StartsWith('U'));
        SchematicNodeState state = severe ? SchematicNodeState.Fault
            : row.DroppedOut || !row.Findings.IsEmpty ? SchematicNodeState.Borderline
            : answers > 0 ? SchematicNodeState.Observed
            : SchematicNodeState.MissingOrInvalid;
        return new SchematicNode(
            $"bus.{row.ModuleId}", PlainWords.Module(row.ModuleId) ?? row.Role, $"Address {row.ModuleId}",
            Margin + (index % ModulesInARow * CellWidth), Margin + ((1 + (index / ModulesInARow)) * CellHeight), CardWidth, CardHeight,
            state, row.Summary, "What the module answered", [], [.. findings.Select(static f => f.RuleId).Distinct(StringComparer.Ordinal)],
            row.Codes, "bus-health",
            [
                .. row.Findings,
                .. health.Links.Where(l => l.ModuleId == row.ModuleId || l.RelatedModuleId == row.ModuleId).Select(static l => l.Hint),
            ]);
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}
