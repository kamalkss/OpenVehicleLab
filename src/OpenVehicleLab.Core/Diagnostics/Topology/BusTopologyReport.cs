using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Topology;

/// <summary>What was seen of the raw CAN bus, when a recording holds frames.</summary>
public sealed record PassiveBusSummary(int DistinctIds, long Frames, int LossEvents);

/// <param name="UnnamedNoAnswers">Questions that got no answer, where no module can be named.</param>
public sealed record BusTopologyReport(
    ImmutableArray<BusModuleNode> Modules, int UnnamedNoAnswers, PassiveBusSummary? PassiveBus);
