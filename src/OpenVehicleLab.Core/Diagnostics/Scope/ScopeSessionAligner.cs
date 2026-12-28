using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Scope;

/// <summary>Where the user says a capture belongs in a recording. Nothing here is worked out by the app.</summary>
/// <param name="ClockSegmentId">The recording's clock the capture is placed on.</param>
/// <param name="TicksPerSecond">The frequency of that clock.</param>
/// <param name="OffsetSeconds">Added to the scope's own time, chosen by the user.</param>
/// <param name="AnchorTicks">Ticks of a bookmark the offset counts from; 0 for the start of the clock.</param>
public sealed record ScopeAlignment(int ClockSegmentId, long TicksPerSecond, decimal OffsetSeconds, long AnchorTicks = 0);

public sealed record ScopeWindowRow(long SessionTicks, decimal ScopeSeconds, ImmutableArray<ScopeSample> Samples);

/// <summary>The rows of a capture around one moment of a recording, one sample per channel.</summary>
public sealed record ScopeWindow(int ClockSegmentId, ImmutableArray<ScopeWindowRow> Rows, string Limitation);

public static class ScopeSessionAligner
{
    public const string Limitation = "Oscilloscope time alignment uses a user-supplied offset and is not hardware-clock locked.";

    // One day either way is far more than any recording needs, and keeps the arithmetic in range.
    private const decimal MaxSeconds = 86_400m;

    public static ScopeWindow Extract(ScopeCapture capture, ScopeAlignment alignment, long targetTicks, decimal secondsBefore, decimal secondsAfter)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(alignment);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(alignment.TicksPerSecond);
        ArgumentOutOfRangeException.ThrowIfNegative(secondsBefore);
        ArgumentOutOfRangeException.ThrowIfNegative(secondsAfter);
        if (Math.Abs(alignment.OffsetSeconds) > MaxSeconds || secondsBefore > MaxSeconds || secondsAfter > MaxSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(alignment), "An offset or window of more than a day is not accepted.");
        }

        decimal rate = alignment.TicksPerSecond;
        decimal from = targetTicks - (secondsBefore * rate);
        decimal to = targetTicks + (secondsAfter * rate);
        var rows = ImmutableArray.CreateBuilder<ScopeWindowRow>();
        for (int i = 0; i < capture.Seconds.Length; i++)
        {
            decimal seconds = capture.Seconds[i];
            if (Math.Abs(seconds) > MaxSeconds)
            {
                continue;
            }

            decimal ticks = alignment.AnchorTicks + ((seconds + alignment.OffsetSeconds) * rate);
            if (ticks >= from && ticks <= to)
            {
                int row = i;
                rows.Add(new ScopeWindowRow((long)decimal.Round(ticks), seconds, [.. capture.Channels.Select(c => c.Samples[row])]));
            }
        }

        return new ScopeWindow(alignment.ClockSegmentId, rows.ToImmutable(), Limitation);
    }
}
