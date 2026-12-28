using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Diagnostics.Schematics;

namespace OpenVehicleLab.Desktop.Schematics;

/// <summary>The four pictures of the open recording, which one is shown and which part is chosen. Use it from one thread.</summary>
public sealed class VisualSystemMapModel
{
    private ImmutableHashSet<string> _replayable = [];
    private string? _nodeId;

    public event EventHandler? Changed;

    public ImmutableArray<SchematicDiagram> Diagrams { get; private set; } = [];

    public SchematicSystemKind SelectedKind { get; private set; }

    public SchematicDiagram? Diagram => Diagrams.FirstOrDefault(d => d.Kind == SelectedKind);

    public SchematicNode? SelectedNode => Diagram?.Nodes.FirstOrDefault(n => n.NodeId == _nodeId);

    public bool HasRecording { get; private set; }

    public SchematicInspector? Inspector => SelectedNode is not { } node ? null : new(
        node.Title,
        node.Subtitle,
        SchematicStateWords.Label(node.State),
        node.DataOriginLabel,
        node.LiveSummary,
        Detail(node),
        node.WikiTopicId,
        [.. node.PrimarySignalIds.Where(_replayable.Contains)]);

    /// <param name="replayable">The signals the replay page can draw for this recording.</param>
    public void Load(
        DiagnosticInvestigationReport report, BaselineComparisonResult? baseline, CarKnowledge knowledge, IEnumerable<string> replayable)
    {
        ArgumentNullException.ThrowIfNull(report);
        HasRecording = report.SessionId is not null;
        _replayable = [.. replayable];
        Diagrams = SchematicDiagramBuilder.Build(report, baseline, knowledge);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Show(SchematicSystemKind kind)
    {
        SelectedKind = kind;
        _nodeId = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Select(string nodeId)
    {
        _nodeId = nodeId;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What the button of a system says, so that a fault elsewhere is not missed.</summary>
    public string Badge(SchematicSystemKind kind)
    {
        SchematicDiagram? diagram = Diagrams.FirstOrDefault(d => d.Kind == kind);
        int faults = diagram?.Nodes.Count(static n => n.State == SchematicNodeState.Fault) ?? 0;
        int borderline = diagram?.Nodes.Count(static n => n.State == SchematicNodeState.Borderline) ?? 0;
        string name = kind switch
        {
            SchematicSystemKind.AirFuelAndCylinders => "Air, Fuel & Cylinders",
            SchematicSystemKind.ExhaustAndCatalysts => "Exhaust & Catalysts",
            SchematicSystemKind.CoolingAndThermostat => "Cooling & Thermostat",
            _ => "Charging & Bus",
        };
        return (faults, borderline) switch
        {
            (0, 0) => name,
            (_, 0) => $"{name}  • {faults} fault",
            (0, _) => $"{name}  • {borderline} borderline",
            _ => $"{name}  • {faults} fault, {borderline} borderline",
        };
    }

    private static string Detail(SchematicNode node)
    {
        var lines = new List<string>();
        if (!node.RelatedDtcs.IsEmpty)
        {
            lines.Add($"Fault codes: {string.Join(", ", node.RelatedDtcs)}");
        }

        if (!node.RelatedRuleIds.IsEmpty)
        {
            lines.Add($"Rules that look at this part: {string.Join(", ", node.RelatedRuleIds)}");
        }

        lines.AddRange(node.Reasons);
        return string.Join(Environment.NewLine + Environment.NewLine, lines);
    }
}
