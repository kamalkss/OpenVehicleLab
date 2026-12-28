using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Discovery;

/// <summary>What a saved recording offers to the signal finders: its broadcasts, its 21/22 replies and its readings.</summary>
/// <param name="FramesCut">True when the recording holds more frames than are searched.</param>
public sealed record RecordedDiscoveryInputs(
    DiagnosticInvestigationReport Report,
    ImmutableArray<CanSignalFrame> Frames,
    ImmutableArray<ObservedResponse> Responses,
    bool FramesCut)
{
    public IReadOnlyDictionary<int, long> TickRates { get; } =
        (Report.ClockSegments.IsDefault ? [] : Report.ClockSegments).ToDictionary(static s => s.SegmentId, static s => s.TickFrequencyHz);

    public ImmutableArray<ReferenceSample> Anchors => ReferenceSample.From(Report, DiscoveryAnchors.Signals);
}
