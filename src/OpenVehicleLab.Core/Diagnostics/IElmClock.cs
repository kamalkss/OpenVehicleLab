using System.Diagnostics;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Monotonic time source for ELM exchange stamps (T01). Production uses <see cref="StopwatchElmClock"/>;
/// tests inject a clock they advance explicitly so stage instants are exact and need no wall-clock sleeps.
/// </summary>
public interface IElmClock
{
    /// <summary>Monotonic elapsed time since the clock's own origin.</summary>
    TimeSpan Elapsed { get; }
}

/// <summary>Production clock backed by <see cref="Stopwatch"/>.</summary>
public sealed class StopwatchElmClock : IElmClock
{
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

    public TimeSpan Elapsed => _stopwatch.Elapsed;
}

/// <summary>Reports time relative to a given origin, so a connection's discovery and recordings share one timeline.</summary>
internal sealed class OriginElmClock(IElmClock inner, TimeSpan origin) : IElmClock
{
    public TimeSpan Elapsed => inner.Elapsed - origin;
}
