using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.FreezeFrames;

/// <summary>One signal across the records of a code. "First" and "last" are by record number, not by time.</summary>
public sealed record FreezeFrameSignalDelta(string SignalId, string? Unit, ImmutableSortedDictionary<byte, decimal> ValuesByRecord)
{
    public decimal FirstValue => ValuesByRecord.Values.First();

    public decimal LastValue => ValuesByRecord.Values.Last();

    public decimal SignedDelta => LastValue - FirstValue;

    public bool Changed => ValuesByRecord.Values.Any(value => value != FirstValue);
}
