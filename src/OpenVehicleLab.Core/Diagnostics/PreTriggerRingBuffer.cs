using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Keeps the last items before a trigger: at most <c>capacity</c> of them, none older than <c>maxAge</c> before the newest.
/// What leaves is counted, never hidden. Not for use from several threads at once.
/// </summary>
public sealed class PreTriggerRingBuffer<T>
{
    private readonly (T Item, TimeSpan Timestamp)[] _items;
    private readonly TimeSpan _maxAge;
    private int _first;

    public PreTriggerRingBuffer(int capacity, TimeSpan maxAge)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxAge, TimeSpan.Zero);
        _items = new (T, TimeSpan)[capacity];
        _maxAge = maxAge;
    }

    public int Count { get; private set; }

    public long EvictedCount { get; private set; }

    /// <param name="timestamp">Never earlier than the one before.</param>
    public void Add(T item, TimeSpan timestamp)
    {
        if (Count > 0)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(timestamp, _items[(_first + Count - 1) % _items.Length].Timestamp);
        }

        if (Count == _items.Length)
        {
            Evict();
        }

        _items[(_first + Count) % _items.Length] = (item, timestamp);
        Count++;
        while (timestamp - _items[_first].Timestamp > _maxAge)
        {
            Evict();
        }
    }

    /// <summary>Oldest first.</summary>
    public ImmutableArray<(T Item, TimeSpan Timestamp)> Snapshot()
    {
        var copy = ImmutableArray.CreateBuilder<(T, TimeSpan)>(Count);
        for (int i = 0; i < Count; i++)
        {
            copy.Add(_items[(_first + i) % _items.Length]);
        }

        return copy.MoveToImmutable();
    }

    private void Evict()
    {
        _items[_first] = default;
        _first = (_first + 1) % _items.Length;
        Count--;
        EvictedCount++;
    }
}
