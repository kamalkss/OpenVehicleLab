using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Can;

/// <summary>
/// Keeps one row per bus, identifier and identifier width, for a recording that is stepped through and for frames that
/// arrive now. Times of different clocks are never compared. Not safe for use from two threads at once.
/// </summary>
public sealed class CanIdTable(int maxIds = CanIdTable.DefaultMaxIds)
{
    public const int DefaultMaxIds = 512;

    /// <summary>An identifier is silent after this many of its own usual pauses.</summary>
    public const double SilentAfterPeriods = 3;

    private static readonly TimeSpan ShortestSilence = TimeSpan.FromMilliseconds(500);

    private readonly SortedDictionary<CanIdKey, Entry> _entries = new(Comparer<CanIdKey>.Create(static (a, b) =>
        (a.BusId, a.CanId, a.IsExtended).CompareTo((b.BusId, b.CanId, b.IsExtended))));

    private int _segment;
    private long _nowTicks;
    private long _unreadable;

    /// <summary>Set when frames were lost, so that a rate is not read as exact.</summary>
    public bool HasGaps { get; set; }

    /// <summary>Frames of identifiers that no longer fitted into the table.</summary>
    public long FramesBeyondLimit { get; private set; }

    public void Clear()
    {
        _entries.Clear();
        _segment = 0;
        _nowTicks = 0;
        _unreadable = 0;
        FramesBeyondLimit = 0;
    }

    /// <summary>A record that could not be read. It may have been a frame of any identifier, so rates across it are incomplete.</summary>
    public void AddUnreadable() => _unreadable++;

    public void Add(CanRawEnvelopeV1 frame, int segmentId, long ticks, long tickFrequencyHz)
    {
        ArgumentNullException.ThrowIfNull(frame);
        _segment = segmentId;
        _nowTicks = ticks;
        if (frame.IsErrorFrame)
        {
            return;
        }

        var key = new CanIdKey(frame.BusId, frame.CanId, frame.IsExtended);
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            if (_entries.Count >= maxIds)
            {
                FramesBeyondLimit++;
                return;
            }

            _entries.Add(key, entry = new Entry());
        }

        entry.Add(frame, segmentId, ticks, tickFrequencyHz, _unreadable);
    }

    /// <param name="sinceLastFrame">Time without any frame while listening, so that a bus that went quiet is noticed too.</param>
    public ImmutableArray<CanIdRow> Rows(TimeSpan sinceLastFrame = default) =>
        [.. _entries.Select(e => e.Value.ToRow(e.Key, _segment, _nowTicks, sinceLastFrame, HasGaps))];

    private sealed class Entry
    {
        private CanRawEnvelopeV1? _latest;
        private ImmutableArray<CanByteCell> _bytes = [];
        private bool _lengthChanged;
        private long _count;
        private long _remoteRequests;
        private int _segment;
        private long _segmentCount;
        private long _firstTicks;
        private long _lastTicks;
        private long _frequency;
        private long _unreadableBefore;
        private bool _incomplete;

        public void Add(CanRawEnvelopeV1 frame, int segmentId, long ticks, long tickFrequencyHz, long unreadable)
        {
            if (_segmentCount == 0 || segmentId != _segment)
            {
                _segment = segmentId;
                _segmentCount = 0;
                _firstTicks = ticks;
                _frequency = tickFrequencyHz;
                _incomplete = false;
            }
            else if (unreadable != _unreadableBefore)
            {
                _incomplete = true;
            }

            _segmentCount++;
            _unreadableBefore = unreadable;
            _lastTicks = ticks;
            if (frame.IsRemoteRequest)
            {
                _remoteRequests++;
                return;
            }

            _count++;
            _bytes = CanByteDiffClassifier.Classify(_latest is null ? [] : _latest.Data.AsSpan(), frame.Data.AsSpan(), _latest is not null);
            _lengthChanged = _latest is not null && _latest.Dlc != frame.Dlc;
            _latest = frame;
        }

        public CanIdRow ToRow(CanIdKey key, int segment, long nowTicks, TimeSpan sinceLastFrame, bool hasGaps)
        {
            var rate = CanObservedRate.Compute(_segmentCount, _firstTicks, _lastTicks, _frequency, hasGaps || _incomplete, "frames were lost or could not be read");
            (CanIdActivity activity, string text) = Judge(rate, segment, nowTicks, sinceLastFrame);
            return new CanIdRow(key, _count, _remoteRequests, rate.ToString(), activity, text, _latest, _bytes, _lengthChanged);
        }

        private (CanIdActivity Activity, string Text) Judge(CanObservedRate rate, int segment, long nowTicks, TimeSpan sinceLastFrame)
        {
            if (segment != _segment)
            {
                return (CanIdActivity.Unknown, "Not seen since the clock restarted");
            }

            if (_frequency <= 0 || nowTicks < _lastTicks)
            {
                return (CanIdActivity.Unknown, "Age unknown");
            }

            double age = ((nowTicks - _lastTicks) / (double)_frequency) + sinceLastFrame.TotalSeconds;
            string seconds = string.Create(CultureInfo.InvariantCulture, $"{age:0.##} s");
            if (rate.Hertz is not { } hertz)
            {
                return (CanIdActivity.Unknown, _segmentCount == 1 ? $"Seen once, {seconds} ago" : $"Age {seconds}, usual pause unknown");
            }

            return age > Math.Max(SilentAfterPeriods / hertz, ShortestSilence.TotalSeconds)
                ? (CanIdActivity.Silent, $"SILENT for {seconds}")
                : (CanIdActivity.Active, $"Active, {seconds} ago");
        }
    }
}
