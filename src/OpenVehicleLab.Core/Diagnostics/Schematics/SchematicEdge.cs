namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>Flow from one part to the next. It is highlighted when either end has a fault or is borderline.</summary>
public sealed record SchematicEdge(string FromNodeId, string ToNodeId, string FlowLabel, bool IsHighlighted);
