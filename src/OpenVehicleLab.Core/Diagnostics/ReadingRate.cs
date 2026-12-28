namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Readings per second over the last few replies. A measurement, not a promise. Safe to use from any thread.</summary>
public sealed class ReadingRate
{
    private const int Window = 20;
    private readonly Queue<long> _ticks = new();
    private readonly Lock _gate = new();
    private long _last;

    /// <param name="ticksMicroseconds">When the reply arrived, on the recording's own clock.</param>
    public void Add(long ticksMicroseconds)
    {
        lock (_gate)
        {
            // Two modules answering one request arrive with the same time: that is one reading.
            if (_ticks.Count > 0 && _last == ticksMicroseconds)
            {
                return;
            }

            _ticks.Enqueue(ticksMicroseconds);
            _last = ticksMicroseconds;
            if (_ticks.Count > Window)
            {
                _ticks.Dequeue();
            }
        }
    }

    public double? PerSecond
    {
        get
        {
            lock (_gate)
            {
                return _ticks.Count > 1 && _last > _ticks.Peek()
                    ? (_ticks.Count - 1) * 1_000_000.0 / (_last - _ticks.Peek())
                    : null;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _ticks.Clear();
        }
    }
}
