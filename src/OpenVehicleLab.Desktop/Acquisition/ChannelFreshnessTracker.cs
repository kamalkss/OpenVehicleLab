using System.Collections.Immutable;
using System.Diagnostics;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Thread-safe per-channel freshness, clock-segment, and bounded rolling history tracker for live acquisition previews.
/// Enforces strict isolation per <see cref="MeasurementChannelKey"/>, computes ages from monotonic host ticks,
/// flags backward device-clock jumps cleanly, and clears all prior session state on <see cref="ResetForNewSession"/>.
/// </summary>
public sealed class ChannelFreshnessTracker
{
    /// <summary>Default bounded rolling sample capacity per channel (matches <c>AcquisitionMonitor.RollingChartPointCap</c>).</summary>
    public const int RollingChartPointCap = 120;

    private readonly object _gate = new();
    private readonly Dictionary<MeasurementChannelKey, ChannelState> _channels = new();
    private readonly Func<long> _getMonotonicTicks;
    private readonly long _monotonicFrequencyHz;
    private readonly Func<DateTimeOffset> _getUtcNow;
    private readonly int _rollingPointCap;

    private string _acquisitionContext;
    private bool _isAcquisitionStopped;
    private long? _globalLastHostMonotonicTicks;
    private long _totalObservationsIngested;
    private MeasurementChannelKey? _selectedChannelKey;

    /// <summary>Initializes a new <see cref="ChannelFreshnessTracker"/>.</summary>
    public ChannelFreshnessTracker(
        string initialAcquisitionContext = "default",
        int rollingPointCap = RollingChartPointCap,
        Func<long>? monotonicTickProvider = null,
        long? monotonicTickFrequencyHz = null,
        Func<DateTimeOffset>? utcNowProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initialAcquisitionContext);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rollingPointCap);

        long freq = monotonicTickFrequencyHz ?? Stopwatch.Frequency;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(freq);

        _acquisitionContext = initialAcquisitionContext.Trim();
        _rollingPointCap = rollingPointCap;
        _getMonotonicTicks = monotonicTickProvider ?? Stopwatch.GetTimestamp;
        _monotonicFrequencyHz = freq;
        _getUtcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Gets the active acquisition session discriminator.</summary>
    public string AcquisitionContext
    {
        get
        {
            lock (_gate)
            {
                return _acquisitionContext;
            }
        }
    }

    /// <summary>Gets the configured per-channel rolling sample buffer capacity.</summary>
    public int RollingPointCap => _rollingPointCap;

    /// <summary>Gets whether acquisition has been marked stopped or disconnected.</summary>
    public bool IsAcquisitionStopped
    {
        get
        {
            lock (_gate)
            {
                return _isAcquisitionStopped;
            }
        }
    }

    /// <summary>Gets the currently selected channel key, or <c>null</c> when cleared.</summary>
    public MeasurementChannelKey? SelectedChannelKey
    {
        get
        {
            lock (_gate)
            {
                return _selectedChannelKey;
            }
        }
    }

    /// <summary>Gets the number of distinct sampled channel keys in the active acquisition context.</summary>
    public int TrackedChannelCount
    {
        get
        {
            lock (_gate)
            {
                return _channels.Count;
            }
        }
    }

    /// <summary>Gets the total number of observations ingested in the active acquisition context.</summary>
    public long TotalObservationsIngested
    {
        get
        {
            lock (_gate)
            {
                return _totalObservationsIngested;
            }
        }
    }

    /// <summary>Gets whether any observation has been received in the active acquisition context.</summary>
    public bool HasGlobalHeartbeat
    {
        get
        {
            lock (_gate)
            {
                return _globalLastHostMonotonicTicks.HasValue;
            }
        }
    }

    /// <summary>
    /// Clears all prior channel histories, ages, discontinuities, and global heartbeat state for a new acquisition session.
    /// </summary>
    public void ResetForNewSession(string acquisitionContext, bool clearSelection = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(acquisitionContext);

        lock (_gate)
        {
            _acquisitionContext = acquisitionContext.Trim();
            _channels.Clear();
            _isAcquisitionStopped = false;
            _globalLastHostMonotonicTicks = null;
            _totalObservationsIngested = 0;
            if (clearSelection)
            {
                _selectedChannelKey = null;
            }
            else if (_selectedChannelKey is not null)
            {
                _selectedChannelKey = _selectedChannelKey.WithAcquisitionContext(_acquisitionContext);
            }
        }
    }

    /// <summary>Marks the active session stopped so sampled channels surface explicit <c>IsStale</c> state.</summary>
    public void MarkAcquisitionStopped()
    {
        lock (_gate)
        {
            _isAcquisitionStopped = true;
        }
    }

    /// <summary>Marks the active session as running/active.</summary>
    public void MarkAcquisitionActive()
    {
        lock (_gate)
        {
            _isAcquisitionStopped = false;
        }
    }

    /// <summary>Sets or clears the currently selected channel key.</summary>
    public void SetSelectedChannel(MeasurementChannelKey? key)
    {
        lock (_gate)
        {
            if (key is null)
            {
                _selectedChannelKey = null;
                return;
            }

            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Channel key context '{key.AcquisitionContext}' does not match active context '{_acquisitionContext}'.",
                    nameof(key));
            }

            _selectedChannelKey = key;
        }
    }

    /// <summary>Clears the current channel selection.</summary>
    public void ClearSelection() => SetSelectedChannel(null);

    /// <summary>
    /// Updates selection against a visible filtered list of keys. When <paramref name="visibleKeys"/> is empty,
    /// <see cref="SelectedChannelKey"/> is explicitly cleared to <c>null</c> so stale channel detail cannot linger.
    /// </summary>
    public MeasurementChannelKey? ApplyVisibleFilter(
        IEnumerable<MeasurementChannelKey> visibleKeys,
        bool autoSelectFirstWhenUnselected = false)
    {
        ArgumentNullException.ThrowIfNull(visibleKeys);

        List<MeasurementChannelKey> matches = [];
        foreach (MeasurementChannelKey candidate in visibleKeys)
        {
            if (candidate is not null)
            {
                matches.Add(candidate);
            }
        }

        lock (_gate)
        {
            if (matches.Count == 0)
            {
                _selectedChannelKey = null;
                return null;
            }

            if (_selectedChannelKey is not null && matches.Contains(_selectedChannelKey))
            {
                return _selectedChannelKey;
            }

            if (autoSelectFirstWhenUnselected && string.Equals(matches[0].AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                _selectedChannelKey = matches[0];
                return _selectedChannelKey;
            }

            _selectedChannelKey = null;
            return null;
        }
    }

    /// <summary>Ingests a live observation, deriving its <see cref="MeasurementChannelKey"/> in the active context.</summary>
    public ChannelFreshnessSnapshot RecordObservation(
        ElmAcquisitionObservation observation,
        DateTimeOffset? hostReceiptUtcOverride = null)
    {
        ArgumentNullException.ThrowIfNull(observation);

        lock (_gate)
        {
            var key = MeasurementChannelKey.FromObservation(observation, _acquisitionContext);
            return RecordObservationLocked(key, observation, hostReceiptUtcOverride);
        }
    }

    /// <summary>Ingests a live observation under an explicit <see cref="MeasurementChannelKey"/> matching the active context.</summary>
    public ChannelFreshnessSnapshot RecordObservation(
        MeasurementChannelKey key,
        ElmAcquisitionObservation observation,
        DateTimeOffset? hostReceiptUtcOverride = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(observation);

        lock (_gate)
        {
            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"Observation key context '{key.AcquisitionContext}' does not match active acquisition context '{_acquisitionContext}'.",
                    nameof(key));
            }

            return RecordObservationLocked(key, observation, hostReceiptUtcOverride);
        }
    }

    /// <summary>
    /// Attempts to ingest an observation for <paramref name="key"/>, returning <c>false</c> cleanly if the key belongs
    /// to an older session that has already been reset.
    /// </summary>
    public bool TryRecordObservation(
        MeasurementChannelKey key,
        ElmAcquisitionObservation observation,
        out ChannelFreshnessSnapshot? snapshot,
        DateTimeOffset? hostReceiptUtcOverride = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(observation);

        lock (_gate)
        {
            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                snapshot = null;
                return false;
            }

            snapshot = RecordObservationLocked(key, observation, hostReceiptUtcOverride);
            return true;
        }
    }

    /// <summary>Gets the separate global stream heartbeat age (elapsed since any channel last received an observation).</summary>
    public TimeSpan? GetGlobalHeartbeatAge()
    {
        lock (_gate)
        {
            return ComputeGlobalHeartbeatAgeLocked(_getMonotonicTicks());
        }
    }

    /// <summary>
    /// Returns the freshness snapshot for <paramref name="key"/>, or <c>null</c> if <paramref name="key"/> is null,
    /// belongs to another acquisition context, or has not yet been sampled.
    /// </summary>
    public ChannelFreshnessSnapshot? GetChannelSnapshot(MeasurementChannelKey? key, TimeSpan? staleAfter = null)
    {
        if (key is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                return null;
            }

            if (!_channels.TryGetValue(key, out ChannelState? state))
            {
                return null;
            }

            long nowTicks = _getMonotonicTicks();
            return BuildSnapshotLocked(key, state, nowTicks, staleAfter);
        }
    }

    /// <summary>
    /// Returns the sampled snapshot for <paramref name="key"/> if present, or an explicit unsampled snapshot when not yet sampled.
    /// Returns <c>null</c> if <paramref name="key"/> is <c>null</c> or belongs to a different acquisition context.
    /// </summary>
    public ChannelFreshnessSnapshot? GetChannelSnapshotOrUnsampled(
        MeasurementChannelKey? key,
        string? displayName = null,
        string? wireCommand = null,
        TimeSpan? staleAfter = null)
    {
        if (key is null)
        {
            return null;
        }

        lock (_gate)
        {
            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                return null;
            }

            long nowTicks = _getMonotonicTicks();
            if (_channels.TryGetValue(key, out ChannelState? state))
            {
                return BuildSnapshotLocked(key, state, nowTicks, staleAfter);
            }

            return ChannelFreshnessSnapshot.CreateUnsampled(
                key,
                string.IsNullOrWhiteSpace(displayName) ? key.SignalId : displayName.Trim(),
                string.IsNullOrWhiteSpace(wireCommand) ? key.OperationId : wireCommand.Trim(),
                isAcquisitionActive: !_isAcquisitionStopped,
                globalStreamHeartbeatAge: ComputeGlobalHeartbeatAgeLocked(nowTicks));
        }
    }

    /// <summary>Returns the freshness snapshot for <see cref="SelectedChannelKey"/>, or <c>null</c> when nothing is selected.</summary>
    public ChannelFreshnessSnapshot? GetSelectedChannelSnapshot(TimeSpan? staleAfter = null)
    {
        lock (_gate)
        {
            if (_selectedChannelKey is null || !_channels.TryGetValue(_selectedChannelKey, out ChannelState? state))
            {
                return null;
            }

            return BuildSnapshotLocked(_selectedChannelKey, state, _getMonotonicTicks(), staleAfter);
        }
    }

    /// <summary>Returns freshness snapshots for all sampled channels in the active acquisition context.</summary>
    public ImmutableArray<ChannelFreshnessSnapshot> GetAllChannelSnapshots(TimeSpan? staleAfter = null)
    {
        lock (_gate)
        {
            if (_channels.Count == 0)
            {
                return [];
            }

            long nowTicks = _getMonotonicTicks();
            var builder = ImmutableArray.CreateBuilder<ChannelFreshnessSnapshot>(_channels.Count);
            foreach (KeyValuePair<MeasurementChannelKey, ChannelState> entry in _channels)
            {
                builder.Add(BuildSnapshotLocked(entry.Key, entry.Value, nowTicks, staleAfter));
            }

            return builder.MoveToImmutable();
        }
    }

    internal ImmutableArray<(ElmAcquisitionObservation Observation, int ClockSegmentId, bool IsClockDiscontinuity)> GetBufferedSamples(
        MeasurementChannelKey? key)
    {
        if (key is null)
        {
            return [];
        }

        lock (_gate)
        {
            if (!string.Equals(key.AcquisitionContext, _acquisitionContext, StringComparison.Ordinal))
            {
                return [];
            }

            if (!_channels.TryGetValue(key, out ChannelState? state))
            {
                return [];
            }

            return state.CopySamples();
        }
    }

    private ChannelFreshnessSnapshot RecordObservationLocked(
        MeasurementChannelKey key,
        ElmAcquisitionObservation observation,
        DateTimeOffset? hostReceiptUtcOverride)
    {
        long nowTicks = _getMonotonicTicks();
        DateTimeOffset receiptUtc = hostReceiptUtcOverride ?? _getUtcNow();

        _globalLastHostMonotonicTicks = nowTicks;
        _totalObservationsIngested++;

        if (!_channels.TryGetValue(key, out ChannelState? state))
        {
            state = new ChannelState(_rollingPointCap);
            _channels[key] = state;
        }

        bool isDiscontinuity = false;
        if (state.ObservationCount == 0)
        {
            if (observation.RelativeTimestampTicks < 0)
            {
                state.ClockSegmentId = 2;
                state.HasClockDiscontinuity = true;
                state.DiscontinuityCount = 1;
                isDiscontinuity = true;
            }
            else
            {
                state.ClockSegmentId = 1;
            }
        }
        else if (observation.RelativeTimestampTicks < state.LastSourceTicks)
        {
            state.ClockSegmentId++;
            state.HasClockDiscontinuity = true;
            state.DiscontinuityCount++;
            isDiscontinuity = true;
        }

        state.LastSourceTicks = observation.RelativeTimestampTicks;
        state.LastHostMonotonicTicks = nowTicks;
        state.LastHostReceiptUtc = receiptUtc;
        state.LatestObservation = observation;
        state.ObservationCount++;
        state.AppendSample(observation, state.ClockSegmentId, isDiscontinuity);
        if (GoodValue(observation, ClassifyValidity(observation)) is { } good)
        {
            double number = DiagnosticSensorCatalogBuilder.ToDouble(good);
            state.Lowest = state.Lowest is { } low && DiagnosticSensorCatalogBuilder.ToDouble(low) <= number ? low : good;
            state.Highest = state.Highest is { } high && DiagnosticSensorCatalogBuilder.ToDouble(high) >= number ? high : good;
        }

        return BuildSnapshotLocked(key, state, nowTicks, staleAfter: null);
    }

    private ChannelFreshnessSnapshot BuildSnapshotLocked(
        MeasurementChannelKey key,
        ChannelState state,
        long nowTicks,
        TimeSpan? staleAfter)
    {
        ElmAcquisitionObservation latest = state.LatestObservation!;
        TimeSpan age = TicksToTimeSpan(nowTicks - state.LastHostMonotonicTicks);
        bool isStale = _isAcquisitionStopped || (staleAfter.HasValue && age > staleAfter.Value);

        SampleValidity validity = ClassifyValidity(latest);
        CapabilityAvailability? availability = latest.Measurement?.Availability
            ?? (latest.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation
                ? CapabilityAvailability.Unsupported
                : null);

        FixedPointValue? validValue = GoodValue(latest, validity);

        string? unit = latest.Measurement?.Unit;
        string? errorDetail = !string.IsNullOrWhiteSpace(latest.ErrorDetail)
            ? latest.ErrorDetail
            : latest.Measurement?.FailureReason;

        string valueDisplay = ChannelFreshnessSnapshot.FormatValueSummary(
            validity,
            latest.QueryOutcome,
            latest.AdapterStatus,
            availability,
            validValue,
            unit,
            isStale);

        string ageDisplay = ChannelFreshnessSnapshot.FormatAgeSummary(isSampled: true, age, isStale);

        string statusLabel = ChannelFreshnessSnapshot.FormatQualityStatus(
            latest.AdapterStatus,
            latest.QueryOutcome,
            availability);
        string discontinuityNote = state.HasClockDiscontinuity
            ? $"   ·   Clock discontinuity ({state.DiscontinuityCount}; Seg #{state.ClockSegmentId})"
            : string.Empty;
        string errorSuffix = string.IsNullOrWhiteSpace(errorDetail)
            ? string.Empty
            : $"   ·   {errorDetail}";
        string qualityDisplay = $"ECU {key.ResponderEcu} · {statusLabel} · {latest.QueryOutcome} · {validity}{discontinuityNote}{errorSuffix}";

        return new ChannelFreshnessSnapshot(
            Key: key,
            DisplayName: latest.Operation.DisplayName,
            WireCommand: latest.Operation.WireCommand,
            ResponderEcu: key.ResponderEcu,
            IsSampled: true,
            IsStale: isStale,
            Age: age,
            LastHostMonotonicTicks: state.LastHostMonotonicTicks,
            LastSourceTicks: state.LastSourceTicks,
            LastHostReceiptUtc: state.LastHostReceiptUtc,
            ClockSegmentId: state.ClockSegmentId,
            HasClockDiscontinuity: state.HasClockDiscontinuity,
            DiscontinuityCount: state.DiscontinuityCount,
            LatestValidity: validity,
            LatestQueryOutcome: latest.QueryOutcome,
            LatestAdapterStatus: latest.AdapterStatus,
            LatestAvailability: availability,
            LatestValue: validValue,
            Unit: unit,
            ErrorDetail: errorDetail,
            ObservationCount: state.ObservationCount,
            RetainedSampleCount: state.RetainedCount,
            GlobalStreamHeartbeatAge: ComputeGlobalHeartbeatAgeLocked(nowTicks),
            ValueDisplayText: valueDisplay,
            AgeDisplayText: ageDisplay,
            QualityDisplayText: qualityDisplay)
        {
            LowestValue = state.Lowest,
            HighestValue = state.Highest,
        };
    }

    private static FixedPointValue? GoodValue(ElmAcquisitionObservation observation, SampleValidity validity) =>
        (validity == SampleValidity.Valid || observation.AdapterStatus == ElmResponseStatus.PartialWithAdapterError)
        && observation.AdapterStatus is ElmResponseStatus.Ok or ElmResponseStatus.PartialWithAdapterError
        && observation.QueryOutcome == DiagnosticQueryOutcome.PositiveResponse
        && observation.Measurement is { Validity: SampleValidity.Valid, Value: { IsInitialized: true } value }
            ? value
            : null;

    private TimeSpan? ComputeGlobalHeartbeatAgeLocked(long nowTicks) =>
        _globalLastHostMonotonicTicks is long lastGlobalTicks
            ? TicksToTimeSpan(nowTicks - lastGlobalTicks)
            : null;

    private TimeSpan TicksToTimeSpan(long deltaTicks)
    {
        if (deltaTicks <= 0)
        {
            return TimeSpan.Zero;
        }

        double seconds = (double)deltaTicks / _monotonicFrequencyHz;
        return TimeSpan.FromSeconds(seconds);
    }

    private static SampleValidity ClassifyValidity(ElmAcquisitionObservation obs)
    {
        if (obs.AdapterStatus == ElmResponseStatus.Timeout || obs.QueryOutcome == DiagnosticQueryOutcome.Timeout)
        {
            return SampleValidity.Timeout;
        }

        if (obs.AdapterStatus == ElmResponseStatus.NoData || obs.QueryOutcome == DiagnosticQueryOutcome.NoResponse)
        {
            return SampleValidity.Missing;
        }

        if (obs.AdapterStatus == ElmResponseStatus.Malformed || obs.QueryOutcome == DiagnosticQueryOutcome.MalformedResponse)
        {
            return SampleValidity.Invalid;
        }

        if (obs.AdapterStatus == ElmResponseStatus.PartialWithAdapterError)
        {
            return obs.Measurement?.Validity ?? SampleValidity.Error;
        }

        if (obs.AdapterStatus != ElmResponseStatus.Ok)
        {
            return SampleValidity.Error;
        }

        if (obs.Measurement is not null)
        {
            return obs.Measurement.Validity;
        }

        return obs.QueryOutcome == DiagnosticQueryOutcome.UnsupportedOperation
            ? SampleValidity.Missing
            : SampleValidity.Missing;
    }

    private sealed class ChannelState
    {
        private readonly (ElmAcquisitionObservation Observation, int ClockSegmentId, bool IsClockDiscontinuity)[] _ring;
        private int _head;
        private int _count;

        public ChannelState(int capacity)
        {
            _ring = new (ElmAcquisitionObservation, int, bool)[capacity];
        }

        public ElmAcquisitionObservation? LatestObservation { get; set; }
        public long LastSourceTicks { get; set; }
        public long LastHostMonotonicTicks { get; set; }
        public DateTimeOffset LastHostReceiptUtc { get; set; }
        public int ClockSegmentId { get; set; }
        public bool HasClockDiscontinuity { get; set; }
        public int DiscontinuityCount { get; set; }
        public int ObservationCount { get; set; }
        public FixedPointValue? Lowest { get; set; }
        public FixedPointValue? Highest { get; set; }
        public int RetainedCount => _count;

        public void AppendSample(ElmAcquisitionObservation obs, int clockSegmentId, bool isClockDiscontinuity)
        {
            if (_count < _ring.Length)
            {
                int tail = (_head + _count) % _ring.Length;
                _ring[tail] = (obs, clockSegmentId, isClockDiscontinuity);
                _count++;
            }
            else
            {
                _ring[_head] = (obs, clockSegmentId, isClockDiscontinuity);
                _head = (_head + 1) % _ring.Length;
            }
        }

        public ImmutableArray<(ElmAcquisitionObservation Observation, int ClockSegmentId, bool IsClockDiscontinuity)> CopySamples()
        {
            var builder = ImmutableArray.CreateBuilder<(ElmAcquisitionObservation, int, bool)>(_count);
            for (int i = 0; i < _count; i++)
            {
                int idx = (_head + i) % _ring.Length;
                builder.Add(_ring[idx]);
            }

            return builder.MoveToImmutable();
        }
    }
}
