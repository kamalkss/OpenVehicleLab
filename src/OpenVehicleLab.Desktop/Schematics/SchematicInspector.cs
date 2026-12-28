using System.Collections.Immutable;

namespace OpenVehicleLab.Desktop.Schematics;

/// <summary>What the panel beside the picture says about the chosen part.</summary>
/// <param name="PlotSignalIds">The values of the part that the open recording can replay.</param>
public sealed record SchematicInspector(
    string Title, string Subtitle, string Status, string DataOrigin, string LiveSummary, string Detail,
    string WikiTopicId, ImmutableArray<string> PlotSignalIds);
