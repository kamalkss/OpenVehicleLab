using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Observed rate of one frame key in device-tick time: (N-1) x tick frequency / (last - first).
/// Device ticks are never compared to host UTC.
/// </summary>
public sealed record CanObservedRate
{
    private CanObservedRate(CanRateState state, double? hertz, string? reason)
    {
        State = state;
        Hertz = hertz;
        Reason = reason;
    }

    public CanRateState State { get; }

    /// <summary>Observed rate in Hz, or null when <see cref="State"/> is Unknown.</summary>
    public double? Hertz { get; }

    /// <summary>Why the rate is unknown or incomplete.</summary>
    public string? Reason { get; }

    public static CanObservedRate Unknown(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new CanObservedRate(CanRateState.Unknown, null, reason);
    }

    public static CanObservedRate Compute(long frameCount, long firstTicks, long lastTicks, long tickFrequencyHz, bool incomplete, string? incompleteReason)
    {
        if (frameCount < 2)
        {
            return Unknown("fewer than two frames observed");
        }

        if (tickFrequencyHz <= 0)
        {
            return Unknown("clock segment tick frequency not registered");
        }

        long elapsed = lastTicks - firstTicks;
        if (elapsed == 0)
        {
            return Unknown("equal device ticks");
        }

        if (elapsed < 0)
        {
            return Unknown("device ticks not increasing");
        }

        double hertz = (frameCount - 1) * (double)tickFrequencyHz / elapsed;
        return incomplete
            ? new CanObservedRate(CanRateState.Incomplete, hertz, incompleteReason ?? "gap inside observed span")
            : new CanObservedRate(CanRateState.Measured, hertz, null);
    }

    public override string ToString() => State switch
    {
        CanRateState.Unknown => $"unknown ({Reason})",
        CanRateState.Incomplete => string.Create(CultureInfo.InvariantCulture, $"{Hertz:0.###} Hz (incomplete: {Reason})"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{Hertz:0.###} Hz"),
    };
}
