namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Bounded per-key summary. The rate is computed only inside one session and clock segment.</summary>
public sealed record CanFrameKeySummary(
    CanFrameKey Key,
    long FrameCount,
    long FirstAppendIndex,
    long LastAppendIndex,
    long FirstTicks,
    long LastTicks,
    long TickFrequencyHz,
    CanObservedRate Rate,
    byte LastDlc,
    ReadOnlyMemory<byte> LastData);
