using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Schematics;

/// <summary>One part of a system picture. Positions are in the units of the diagram's canvas.</summary>
/// <param name="DataOriginLabel">How the values of this part are made, so that an estimate is not read as a measurement.</param>
/// <param name="PrimarySignalIds">The values of this part, as they are named in replay.</param>
/// <param name="RelatedDtcs">Fault codes in the recording that are about this part.</param>
/// <param name="Reasons">Why the state is what it is: codes, findings, drift and links between modules.</param>
public sealed record SchematicNode(
    string NodeId,
    string Title,
    string Subtitle,
    double X,
    double Y,
    double Width,
    double Height,
    SchematicNodeState State,
    string LiveSummary,
    string DataOriginLabel,
    ImmutableArray<string> PrimarySignalIds,
    ImmutableArray<string> RelatedRuleIds,
    ImmutableArray<string> RelatedDtcs,
    string WikiTopicId,
    ImmutableArray<string> Reasons);
