using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>One system picture. It is our own simplified drawing, not a wiring diagram of any car.</summary>
public sealed record SchematicDiagram(
    SchematicSystemKind Kind,
    string Title,
    string Subtitle,
    double CanvasWidth,
    double CanvasHeight,
    ImmutableArray<SchematicNode> Nodes,
    ImmutableArray<SchematicEdge> Edges,
    string SummaryLine);
