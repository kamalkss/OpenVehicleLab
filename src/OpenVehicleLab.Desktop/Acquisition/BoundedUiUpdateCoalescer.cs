using System.Diagnostics;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Bounded coalescing scheduler for bursty UI observation previews.
/// Coalesces repeated updates per <see cref="MeasurementChannelKey"/> within <see cref="MinFlushInterval"/>
/// while always retaining the latest sample, bounding pending keys to <see cref="MaxPendingKeysCap"/>,
/// and never suppressing or throttling durable SQLite recording.
/// </summary>
public sealed class BoundedUiUpdateCoalescer
{
    /// <summary>Default hard upper bound on distinct pending channel keys held between UI flushes.</summary>
    public const int DefaultMaxPendingKeys = 256;

    private readonly object _gate = new();
    private readonly object _flushDispatchGate = new();
    private readonly Dictionary<MeasurementChannelKey, ElmAcquisitionObservation> _pending = new();
    private readonly Queue<MeasurementChannelKey> _pendingOrder = new();
    private readonly List<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>> _dispatchBuffer = [];

    private readonly Action<IReadOnlyList<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>>> _onFlush;
    private readonly Action<Action, TimeSpan>? _scheduleFlush;
    private readonly Func<long> _getMonotonicTicks;
    private readonly long _monotonicFrequencyHz;
    private readonly long _minFlushIntervalTicks;
    private readonly Action _executeScheduledFlushDelegate;

    private long? _lastFlushTicks;
    private bool _flushScheduled;
    private long _observationsIngested;
    private long _uiFlushesExecuted;
    private long _coalescedCount;
    private long _overflowEvictedCount;
    private long _scheduledCallbackCount;
    private int _maxPendingKeys;

    /// <summary>Initializes a new <see cref="BoundedUiUpdateCoalescer"/>.</summary>
    public BoundedUiUpdateCoalescer(
        TimeSpan minFlushInterval,
        Action<IReadOnlyList<KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation>>> onFlush,
        Action<Action, TimeSpan>? scheduleFlush = null,
        Func<long>? monotonicTickProvider = null,
        long? monotonicTickFrequencyHz = null,
        int maxPendingKeys = DefaultMaxPendingKeys)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minFlushInterval, TimeSpan.Zero);
        ArgumentNullException.ThrowIfNull(onFlush);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxPendingKeys);

        long freq = monotonicTickFrequencyHz ?? Stopwatch.Frequency;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(freq);

        MinFlushInterval = minFlushInterval;
        _onFlush = onFlush;
        _scheduleFlush = scheduleFlush;
        _getMonotonicTicks = monotonicTickProvider ?? Stopwatch.GetTimestamp;
        _monotonicFrequencyHz = freq;
        MaxPendingKeysCap = maxPendingKeys;
        _minFlushIntervalTicks = (long)Math.Ceiling(minFlushInterval.TotalSeconds * freq);
        _executeScheduledFlushDelegate = ExecuteScheduledFlush;
    }

    /// <summary>Minimum elapsed monotonic interval between scheduled UI flushes.</summary>
    public TimeSpan MinFlushInterval { get; }

    /// <summary>Configured maximum number of distinct pending keys permitted in the buffer.</summary>
    public int MaxPendingKeysCap { get; }

    /// <summary>Observed high-water mark of distinct pending keys (always &lt;= <see cref="MaxPendingKeysCap"/>).</summary>
    public int MaxPendingKeys
    {
        get
        {
            lock (_gate)
            {
                return _maxPendingKeys;
            }
        }
    }

    /// <summary>Current number of distinct pending channel keys awaiting UI flush.</summary>
    public int PendingKeyCount
    {
        get
        {
            lock (_gate)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Total number of UI preview observations ingested by the coalescer.</summary>
    public long ObservationsIngested
    {
        get
        {
            lock (_gate)
            {
                return _observationsIngested;
            }
        }
    }

    /// <summary>Total number of UI batch flushes actually executed.</summary>
    public long UiFlushesExecuted
    {
        get
        {
            lock (_gate)
            {
                return _uiFlushesExecuted;
            }
        }
    }

    /// <summary>Number of redundant per-key updates superseded by a newer sample before flush.</summary>
    public long CoalescedCount
    {
        get
        {
            lock (_gate)
            {
                return _coalescedCount;
            }
        }
    }

    /// <summary>Number of oldest pending keys evicted because <see cref="MaxPendingKeysCap"/> was reached.</summary>
    public long OverflowEvictedCount
    {
        get
        {
            lock (_gate)
            {
                return _overflowEvictedCount;
            }
        }
    }

    /// <summary>Number of flush callbacks scheduled through the dispatcher/scheduler seam.</summary>
    public long ScheduledCallbackCount
    {
        get
        {
            lock (_gate)
            {
                return _scheduledCallbackCount;
            }
        }
    }

    /// <summary>
    /// Enqueues a live UI observation for <paramref name="key"/>, overwriting any pending sample for the same key
    /// and scheduling at most one pending UI flush callback.
    /// </summary>
    public void Enqueue(MeasurementChannelKey key, ElmAcquisitionObservation observation)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(observation);

        bool shouldSchedule = false;
        TimeSpan scheduledDelay = TimeSpan.Zero;

        lock (_gate)
        {
            _observationsIngested++;

            if (_pending.ContainsKey(key))
            {
                _pending[key] = observation;
                _coalescedCount++;
            }
            else
            {
                if (_pending.Count >= MaxPendingKeysCap && _pendingOrder.TryDequeue(out MeasurementChannelKey? evictedKey))
                {
                    if (_pending.Remove(evictedKey))
                    {
                        _overflowEvictedCount++;
                    }
                }

                _pending[key] = observation;
                _pendingOrder.Enqueue(key);
                if (_pending.Count > _maxPendingKeys)
                {
                    _maxPendingKeys = _pending.Count;
                }
            }

            if (_scheduleFlush is not null && !_flushScheduled)
            {
                long nowTicks = _getMonotonicTicks();
                if (_lastFlushTicks is null || _minFlushIntervalTicks <= 0)
                {
                    scheduledDelay = TimeSpan.Zero;
                }
                else
                {
                    long elapsed = nowTicks - _lastFlushTicks.Value;
                    scheduledDelay = elapsed >= _minFlushIntervalTicks
                        ? TimeSpan.Zero
                        : TicksToTimeSpan(_minFlushIntervalTicks - elapsed);
                }

                _flushScheduled = true;
                _scheduledCallbackCount++;
                shouldSchedule = true;
            }
        }

        if (shouldSchedule)
        {
            _scheduleFlush!(_executeScheduledFlushDelegate, scheduledDelay);
        }
    }

    /// <summary>
    /// Flushes pending updates only if <see cref="MinFlushInterval"/> has elapsed since the previous flush (or no flush
    /// has executed yet). Returns <c>true</c> if a flush batch was dispatched.
    /// </summary>
    public bool TryFlushDue()
    {
        lock (_flushDispatchGate)
        {
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    return false;
                }

                long nowTicks = _getMonotonicTicks();
                if (_lastFlushTicks is long lastTicks && _minFlushIntervalTicks > 0)
                {
                    if (nowTicks - lastTicks < _minFlushIntervalTicks)
                    {
                        return false;
                    }
                }

                DrainPendingToDispatchBufferLocked(nowTicks);
            }

            InvokeFlushCallbackAndClearBuffer();
            return true;
        }
    }

    /// <summary>Immediately flushes all pending updates regardless of <see cref="MinFlushInterval"/> (for example on stop).</summary>
    public bool FlushPending()
    {
        lock (_flushDispatchGate)
        {
            lock (_gate)
            {
                if (_pending.Count == 0)
                {
                    _flushScheduled = false;
                    return false;
                }

                DrainPendingToDispatchBufferLocked(_getMonotonicTicks());
            }

            InvokeFlushCallbackAndClearBuffer();
            return true;
        }
    }

    /// <summary>Clears pending updates and resets all coalescer counters for a new acquisition session.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _pending.Clear();
            _pendingOrder.Clear();
            _lastFlushTicks = null;
            _flushScheduled = false;
            _observationsIngested = 0;
            _uiFlushesExecuted = 0;
            _coalescedCount = 0;
            _overflowEvictedCount = 0;
            _scheduledCallbackCount = 0;
            _maxPendingKeys = 0;
        }
    }

    private void ExecuteScheduledFlush()
    {
        lock (_flushDispatchGate)
        {
            lock (_gate)
            {
                _flushScheduled = false;
                if (_pending.Count == 0)
                {
                    return;
                }

                DrainPendingToDispatchBufferLocked(_getMonotonicTicks());
            }

            InvokeFlushCallbackAndClearBuffer();
        }
    }

    private void DrainPendingToDispatchBufferLocked(long nowTicks)
    {
        _dispatchBuffer.Clear();
        foreach (KeyValuePair<MeasurementChannelKey, ElmAcquisitionObservation> entry in _pending)
        {
            _dispatchBuffer.Add(entry);
        }

        _pending.Clear();
        _pendingOrder.Clear();
        _flushScheduled = false;
        _lastFlushTicks = nowTicks;
        _uiFlushesExecuted++;
    }

    private void InvokeFlushCallbackAndClearBuffer()
    {
        try
        {
            _onFlush(_dispatchBuffer);
        }
        finally
        {
            _dispatchBuffer.Clear();
        }
    }

    private TimeSpan TicksToTimeSpan(long deltaTicks)
    {
        if (deltaTicks <= 0)
        {
            return TimeSpan.Zero;
        }

        return TimeSpan.FromSeconds((double)deltaTicks / _monotonicFrequencyHz);
    }
}
