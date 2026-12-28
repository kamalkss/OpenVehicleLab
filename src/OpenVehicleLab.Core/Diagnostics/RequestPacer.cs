namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Keeps questions through a commercial adapter to a small part of the car's bus, and waits longer when replies slow
/// down. No clock of its own: the caller says how long each exchange took and how many frames it put on the bus.
/// </summary>
public sealed class RequestPacer
{
    private const int BitsPerFrame = 135;      // a full classic CAN frame with bit stuffing
    private const int MaxBitsPerSecond = 25_000; // 5 % of 500 kbit/s
    private const int Window = 15;
    private static readonly TimeSpan SmallestBaseline = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan LongestWait = TimeSpan.FromSeconds(1);

    private readonly Queue<TimeSpan> _recent = new(Window);
    private TimeSpan? _baseline;
    private TimeSpan _wait;
    private int _frames;

    /// <summary>How often the replies slowed to more than twice their first typical time.</summary>
    public int Backoffs { get; private set; }

    /// <summary>The least time between the starts of the last question and the next.</summary>
    public TimeSpan MinimumSpacing
    {
        get
        {
            var quiet = TimeSpan.FromTicks(_frames * BitsPerFrame * TimeSpan.TicksPerSecond / MaxBitsPerSecond);
            return _wait > quiet ? _wait : quiet;
        }
    }

    public void Note(TimeSpan latency, int frames)
    {
        _frames = frames;
        if (_recent.Count == Window)
        {
            _recent.Dequeue();
        }

        _recent.Enqueue(latency);
        if (_recent.Count < Window)
        {
            return;
        }

        TimeSpan median = _recent.Order().ElementAt(Window / 2);
        if (_baseline is not { } baseline)
        {
            _baseline = median > SmallestBaseline ? median : SmallestBaseline;
            return;
        }

        if (median <= baseline * 2)
        {
            _wait = TimeSpan.Zero;
            return;
        }

        if (_wait == TimeSpan.Zero)
        {
            Backoffs++;
        }

        // Rest as long again as a reply now takes.
        _wait = median * 2 > LongestWait ? LongestWait : median * 2;
    }
}
