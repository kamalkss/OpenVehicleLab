using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.FreezeFrames;

/// <summary>
/// The saved records of one code of one module, in ascending record number. A record number is not a time: nothing here
/// says which record was saved first.
/// </summary>
public sealed record MultiFreezeFrameTimeline(
    string? SourceEcu,
    string DisplayCode,
    ImmutableArray<FreezeFrameSnapshotRow> Frames,
    ImmutableArray<FreezeFrameSignalDelta> Signals);
