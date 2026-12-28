using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.FreezeFrames;

/// <summary>One saved record: its number and the values that could be read in it, by signal.</summary>
public sealed record FreezeFrameSnapshotRow(byte RecordNumber, ImmutableSortedDictionary<string, decimal> Values);
