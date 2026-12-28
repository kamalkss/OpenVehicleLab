using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Bounded sequential IObservationSource executing reviewed read-only ELM/STN operations through a single
/// ElmAcquisitionSession and emitting immutable ovl.obd.raw.v1 records into RecordingCoordinator.
/// </summary>
public sealed partial class ElmObservationSource : IObservationSource
{
    private readonly ElmAcquisitionSession _session;
    private readonly ImmutableArray<ElmApprovedOperation> _polledOperations;
    private readonly TimeSpan _pollInterval;
    private readonly int _maxCycles;
    private readonly Action<ElmAcquisitionObservation>? _onObservation;
    private readonly CancellationToken _stopToken;
    private readonly SingleUseSourceGuard _guard = new();

    internal ElmObservationSource(
        ElmAcquisitionSession session,
        IEnumerable<ElmApprovedOperation> polledOperations,
        TimeSpan pollInterval,
        int maxCycles,
        Action<ElmAcquisitionObservation>? onObservation,
        CancellationToken stopToken)
    {
        _session = session;
        ElmApprovedOperation[] ops = polledOperations.ToArray();
        if (ops.Length == 0)
        {
            throw new ArgumentException("At least one approved operation is required to record.", nameof(polledOperations));
        }

        foreach (ElmApprovedOperation op in ops)
        {
            if (!ElmOperationPolicy.IsApproved(op) || op.IsAdapterConfig || ElmOperationPolicy.IsBatch(op))
            {
                throw new InvalidOperationException($"Operation '{op.WireCommand}' is not permitted for diagnostic polling.");
            }
        }

        if (maxCycles < 1 || maxCycles > session.Profile.MaxCycles)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCycles), $"Bounded cycle count must be in [1, {session.Profile.MaxCycles}].");
        }

        if (session.Profile.IsCarReader)
        {
            ops = [.. ops.Where(IsWorthAsking)];
            if (ops.Length == 0)
            {
                throw new InvalidOperationException("The car does not support any of the selected values.");
            }
        }

        _polledOperations = [.. ops];
        _pollInterval = pollInterval < TimeSpan.Zero ? TimeSpan.Zero : pollInterval;
        _maxCycles = maxCycles;
        _onObservation = onObservation;
        _stopToken = stopToken;
        Descriptor = Describe(session);
    }

    /// <summary>Listens only: records broadcasts for a fixed time and asks nothing.</summary>
    internal ElmObservationSource(ElmAcquisitionSession session, TimeSpan listenFor, CancellationToken stopToken)
    {
        _session = session;
        _polledOperations = [];
        _listenFor = listenFor;
        _stopToken = stopToken;
        Descriptor = Describe(session);
    }

    private static SourceDescriptor Describe(ElmAcquisitionSession session) =>
        new(
            new Provenance(
                session.Provenance.Origin,
                session.Provenance.Method,
                session.Provenance.Verification,
                session.SourceId,
                "1.0.0",
                generatorId: session.Provenance.IsSynthetic ? session.SourceId : null,
                generatorVersion: session.Provenance.IsSynthetic ? "1.0.0" : null,
                scenarioId: session.ScenarioId,
                scenarioVersion: "1.0",
                scenarioContentHash: null,
                seed: session.Provenance.IsSynthetic ? 1UL : null),
            schemaVersion: "1.0",
            maxPayloadBytes: EvidenceLimits.MaxRawPayloadBytes,
            expectedObservationCount: null);

    public SourceDescriptor Descriptor { get; }

    /// <summary>
    /// How many reads that are done once per connection still wait for their answer. It can grow, because an answer may
    /// name more items. Null while the fault codes are read, when it is not known yet. For showing progress only.
    /// </summary>
    public int? OneTimeReadsLeft => Volatile.Read(ref _oneTimeReadsLeft) is var left and >= 0 ? left : null;

    private int _oneTimeReadsLeft = -1;

    public IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken = default)
    {
        _guard.ThrowIfDisposed();
        return WithBookmarksAsync(
            _session.Profile.RecordBroadcasts
                ? ReadWithBroadcastsAsync(cancellationToken)
                : ReadCoreAsync(cancellationToken, CancellationToken.None),
            cancellationToken);
    }

    public ValueTask DisposeAsync()
    {
        _guard.MarkDisposed();
        _session.NotifyRecordingSourceDisposed();
        return ValueTask.CompletedTask;
    }

    private async IAsyncEnumerable<SourceEvent> ReadCoreAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken,
        CancellationToken _unused)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopToken);
        CancellationToken ct = linkedCts.Token;

        var sw = new OriginElmClock(_session.Clock, _session.TimelineOrigin);
        long seq = 0;
        var seg = new ClockSegment(1, _session.SourceId, _session.ClockKind, 1_000_000);
        yield return new ClockSegmentAnnouncement(seg);

        // Emit cached capability discovery responses first so persisted sessions carry ECU bitmap context.
        foreach (ElmAcquisitionObservation disc in _session.DiscoveryObservations)
        {
            if (disc.AdapterStatus != ElmResponseStatus.Ok)
            {
                // T06 / ADR 0003: a failed discovery reply is evidence, not a measurement. It is persisted as an
                // EvidenceRecord and does not count toward CommittedObservationCount.
                yield return FailedExchangeEvidence(
                    _session.Provenance.Verification,
                    disc.Operation, disc.AdapterStatus, disc.RawTranscript, disc.RelativeTimestampTicks, ++seq, "obd/elm/discovery");
                continue;
            }

            if (disc.Measurement is null)
            {
                byte[] bytes = Convert.FromHexString(
                    string.Concat(disc.RawTranscript.Where(static ch => !char.IsWhiteSpace(ch))));
                if (bytes.Length >= 2)
                {
                    OwnedBytes env = new ObdRawEnvelopeV1(
                        ObdRawPayloadKind.CompleteApplicationPayload,
                        _session.Provenance.Verification,
                        disc.SourceEcu,
                        disc.Operation.ExpectedService,
                        disc.Operation.ExpectedParameterId,
                        disc.Operation.ExpectedFrame,
                        $"elm-discovery:{_session.ProtocolDescription}",
                        [.. bytes]).Encode();
                    yield return new EvidenceEvent(new ClockTimestamp(1, disc.RelativeTimestampTicks), env, "obd/elm/discovery", ++seq);
                }
            }
        }

        // Emit DTC scans + selected measurements sequentially (strictly one request in flight).
        ElmApprovedOperation[] initialDtcs =
        [
            ElmOperationPolicy.ReadStoredDtcs,
            ElmOperationPolicy.ReadPendingDtcs,
            ElmOperationPolicy.ReadPermanentDtcs,
        ];

        foreach (SourceEvent ev in await SampleAdapterVoltageAsync(sw, seq, ct).ConfigureAwait(false))
        {
            seq++;
            yield return ev;
        }

        foreach (ElmApprovedOperation dtcOp in initialDtcs)
        {
            ct.ThrowIfCancellationRequested();
            if (_session.IsBlocked(dtcOp))
            {
                continue;
            }

            List<SourceEvent> events = await ExecuteAndBuildEventsAsync(dtcOp, sw, seq, ct).ConfigureAwait(false);
            seq += events.Count;
            foreach (SourceEvent ev in events)
            {
                yield return ev;
            }

            ThrowIfReaderStopped();
        }

        // Read once per connection: what does not change while connected. Short replies come before the live values.
        // Long ones are read one per round afterwards, so an adapter that freezes on one does not cost the live values.
        var early = new Queue<ElmApprovedOperation>();
        var later = new Queue<ElmApprovedOperation>();
        if (_session.Profile.IsCarReader)
        {
            if (_storedCodesSeen)
            {
                // What the engine was doing when the code was stored.
                foreach (ElmApprovedOperation frameOp in FreezeFrameOperations)
                {
                    early.Enqueue(frameOp);
                }
            }

            // Every item the car lists, whether chosen for live reading or not.
            foreach (byte pid in _session.DiscoveredSupportedPids.Order())
            {
                ElmApprovedOperation? named = ElmOperationPolicy.PolledMeasurementOperations
                    .FirstOrDefault(o => o.ExpectedService == 0x01 && o.ExpectedParameterId == pid);
                if (named is null)
                {
                    EnqueueExtended(early, 0x01, pid);
                }
                else if (!_polledOperations.Contains(named))
                {
                    early.Enqueue(named);
                }
            }

            later.Enqueue(ElmOperationPolicy.CalibrationId);
            later.Enqueue(ElmOperationPolicy.CalibrationVerificationNumber);
            later.Enqueue(ElmOperationPolicy.EcuName);
            later.Enqueue(ElmOperationPolicy.SupportedMonitors);
            EnqueueExtended(later, 0x06, 0x00);
            EnqueueExtended(later, 0x09, 0x00);
        }

        // Counted when the answer is in, so zero means that nothing is still waiting.
        void CountOneTimeReads() => Volatile.Write(ref _oneTimeReadsLeft, early.Count + later.Count);
        CountOneTimeReads();

        while (early.TryDequeue(out ElmApprovedOperation? onceOp))
        {
            foreach (SourceEvent ev in await ReadOnceAsync(onceOp, early, sw, seq, ct).ConfigureAwait(false))
            {
                seq++;
                yield return ev;
            }

            ThrowIfReaderStopped();
            CountOneTimeReads();
        }

        // CAR-51: live polling may use learned reply counts (the profile and a commercial adapter decide). With a few
        // values chosen, every one is read every round.
        _session.UseReplyCount = true;
        bool anyFast = !IsFocus(_session.Profile, _polledOperations.Length) && _polledOperations.Any(static o => RoundsBetween(o) == 1);
        for (int cycle = 0; cycle < _maxCycles && seq < _session.Profile.MaxRecords && !BroadcastLimitReached; cycle++)
        {
            ct.ThrowIfCancellationRequested();
            if (_polledOperations.All(_session.IsBlocked))
            {
                break; // Nothing left that may be asked again without a new connection.
            }

            foreach (SourceEvent ev in await SampleAdapterVoltageAsync(sw, seq, ct).ConfigureAwait(false))
            {
                seq++;
                yield return ev;
            }

            ElmApprovedOperation[] due = [.. _polledOperations.Where(op => !_session.IsBlocked(op)
                && !(_session.Profile.IsCarReader && anyFast && cycle % RoundsBetween(op) != 0))];
            foreach (ElmApprovedOperation[] together in PlanRequests(due))
            {
                ct.ThrowIfCancellationRequested();
                bool asked = false;
                if (together.Length > 1 && _session.CanBatch)
                {
                    (List<SourceEvent> shared, asked) = await ExecuteBatchAsync(together, sw, seq, ct).ConfigureAwait(false);
                    seq += shared.Count;
                    foreach (SourceEvent ev in shared)
                    {
                        yield return ev;
                    }

                    ThrowIfReaderStopped();
                }

                // One by one: a value on its own, or every value of a shared request that was refused.
                foreach (ElmApprovedOperation op in asked ? [] : together)
                {
                    if (_session.IsBlocked(op))
                    {
                        continue;
                    }

                    ct.ThrowIfCancellationRequested();
                    List<SourceEvent> events = await ExecuteAndBuildEventsAsync(op, sw, seq, ct).ConfigureAwait(false);
                    seq += events.Count;
                    foreach (SourceEvent ev in events)
                    {
                        yield return ev;
                    }

                    ThrowIfReaderStopped();
                }
            }

            if (later.TryDequeue(out ElmApprovedOperation? longOp))
            {
                foreach (SourceEvent ev in await ReadOnceAsync(longOp, later, sw, seq, ct).ConfigureAwait(false))
                {
                    seq++;
                    yield return ev;
                }

                ThrowIfReaderStopped();
                CountOneTimeReads();
            }

            if (cycle + 1 < _maxCycles && _pollInterval > TimeSpan.Zero)
            {
                await Task.Delay(_pollInterval, ct).ConfigureAwait(false);
            }
        }

        // A short recording ends before every long reply had its turn.
        while (seq < _session.Profile.MaxRecords && later.TryDequeue(out ElmApprovedOperation? restOp))
        {
            ct.ThrowIfCancellationRequested();
            foreach (SourceEvent ev in await ReadOnceAsync(restOp, later, sw, seq, ct).ConfigureAwait(false))
            {
                seq++;
                yield return ev;
            }

            ThrowIfReaderStopped();
            CountOneTimeReads();
        }
    }

    private TimeSpan? _voltageSampledAt;

    /// <summary>The adapter's own voltage, when it is time for it again.</summary>
    private async Task<List<SourceEvent>> SampleAdapterVoltageAsync(
        OriginElmClock segmentClock, long seq, CancellationToken cancellationToken)
    {
        if (_session.Profile.AdapterVoltageInterval is not { } every
            || (_voltageSampledAt is { } at && _session.Clock.Elapsed - at < every))
        {
            return [];
        }

        _voltageSampledAt = _session.Clock.Elapsed;
        // CAR-71: an adapter is never left owing a reply.
        string? reply = await _session.ReadAdapterVoltageAsync(CancellationToken.None).ConfigureAwait(false);
        ThrowIfReaderStopped();
        cancellationToken.ThrowIfCancellationRequested();
        if (reply is null)
        {
            return [];
        }

        if (AdapterVoltageRecord.TryParse(reply, out FixedPointValue volts))
        {
            _session.NoteBattery(DiagnosticSensorCatalogBuilder.ToDouble(volts));
        }

        long ticks = segmentClock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);
        return [new EvidenceEvent(new ClockTimestamp(1, ticks), AdapterVoltageRecord.Encode(reply), AdapterVoltageRecord.Channel, seq + 1)];
    }

    /// <summary>Reads one one-time item and queues whatever its answer says is also there.</summary>
    private async Task<List<SourceEvent>> ReadOnceAsync(
        ElmApprovedOperation op,
        Queue<ElmApprovedOperation> queue,
        OriginElmClock segmentClock,
        long seq,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_session.IsBlocked(op))
        {
            return [];
        }

        List<SourceEvent> events = await ExecuteAndBuildEventsAsync(op, segmentClock, seq, cancellationToken).ConfigureAwait(false);
        if (_session.State == ElmAcquisitionState.Faulted)
        {
            return events;
        }

        EnqueueDeclared(queue, op);
        if (op == ElmOperationPolicy.Discovery0200)
        {
            foreach (ElmApprovedOperation extra in ElmOperationPolicy.FreezeFrameExtras)
            {
                if (DeclaredByLastReply(prefixLength: 3, parameter: extra.ExpectedParameterId!.Value, rangeBase: 0x00))
                {
                    queue.Enqueue(extra);
                }
            }
        }
        else if (op == ElmOperationPolicy.SupportedMonitors)
        {
            foreach (ElmApprovedOperation monitor in ElmOperationPolicy.MisfireMonitors)
            {
                if (DeclaredByLastReply(prefixLength: 2, parameter: monitor.ExpectedParameterId!.Value, rangeBase: 0xA0))
                {
                    queue.Enqueue(monitor);
                }
            }
        }

        return events;
    }

    /// <summary>Whether every chosen value is read in every round.</summary>
    public static bool IsFocus(ElmConnectionProfile profile, int chosenValues)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return profile.IsGenericAdapter && chosenValues <= FocusValues;
    }

    private const int PairedEveryCycles = 3;
    private const int SlowEveryCycles = 10;
    private const int FocusValues = 4;

    private static readonly ImmutableArray<ElmApprovedOperation> FreezeFrameOperations =
    [
        ElmOperationPolicy.Discovery0200,
        ElmOperationPolicy.FreezeFrameDtc,
        ElmOperationPolicy.FreezeFrameCoolantTemp,
        ElmOperationPolicy.FreezeFrameEngineSpeed,
    ];

    private bool _storedCodesSeen;
    private ImmutableArray<ElmParsedResponderPayload> _lastResponders = [];

    private static void EnqueueExtended(Queue<ElmApprovedOperation> queue, byte service, byte parameter)
    {
        if (ElmOperationPolicy.TryGetExtendedRead(service, parameter, out ElmApprovedOperation? op) && !queue.Contains(op!))
        {
            queue.Enqueue(op!);
        }
    }

    /// <summary>After a "what do you support" answer, queues each listed item, including the next list.</summary>
    private void EnqueueDeclared(Queue<ElmApprovedOperation> queue, ElmApprovedOperation asked)
    {
        if (asked.ExpectedService is not (0x01 or 0x02 or 0x06 or 0x09)
            || asked.ExpectedParameterId is not byte rangeBase || !ObdCapabilityTracker.IsBitmapParameter(rangeBase))
        {
            return;
        }

        byte service = asked.ExpectedService.Value;
        for (int parameter = rangeBase + 1; parameter <= Math.Min(rangeBase + 0x20, 0xFF); parameter++)
        {
            if (DeclaredByLastReply(service == 0x02 ? 3 : 2, (byte)parameter, rangeBase))
            {
                EnqueueExtended(queue, service, (byte)parameter);
            }
        }
    }

    /// <summary>Whether any module's supported-values answer to the last question names this parameter.</summary>
    private bool DeclaredByLastReply(int prefixLength, byte parameter, byte rangeBase)
    {
        int bit = parameter - rangeBase - 1;
        return bit is >= 0 and < 32 && _lastResponders.Any(r =>
            r.ApplicationPayload.Length >= prefixLength + 4
            && r.ApplicationPayload[1] == rangeBase
            && (r.ApplicationPayload[prefixLength + (bit / 8)] & (0x80 >> (bit % 8))) != 0);
    }

    /// <summary>
    /// How often a value is asked when there are many. Values that move quickly: every round. Values the checks pair
    /// with them (coolant temperature, long-term trim, module voltage, oxygen sensors): every third. Everything else:
    /// every tenth, so adding values does not slow engine speed down much.
    /// </summary>
    private static int RoundsBetween(ElmApprovedOperation op) => op.ExpectedParameterId switch
    {
        0x04 or 0x06 or 0x08 or 0x0B or 0x0C or 0x0D or 0x0E or 0x10 or 0x11 or 0x23 or 0x49 => 1,
        0x05 or 0x07 or 0x09 or 0x42 or (>= 0x14 and <= 0x1B) or (>= 0x24 and <= 0x2B) or (>= 0x34 and <= 0x3B) => PairedEveryCycles,
        _ => SlowEveryCycles,
    };

    /// <summary>
    /// Puts the due values into requests: values of one tier that the car lists and whose length is known are asked
    /// together, up to six; every other value is asked on its own. The order of the first value of each request stays.
    /// </summary>
    private List<ElmApprovedOperation[]> PlanRequests(ElmApprovedOperation[] due)
    {
        var requests = new List<List<ElmApprovedOperation>>(due.Length);
        var open = new Dictionary<int, List<ElmApprovedOperation>>();
        foreach (ElmApprovedOperation op in due)
        {
            bool shareable = _session.CanBatch && op is { ExpectedService: 0x01, ExpectedParameterId: byte pid }
                && _session.DiscoveredSupportedPids.Contains(pid) && ObdMultiPid.TryGetDataLength(pid, out _);
            int tier = RoundsBetween(op);
            if (shareable && open.TryGetValue(tier, out List<ElmApprovedOperation>? request) && request.Count < ObdMultiPid.MaxParameters)
            {
                request.Add(op);
                continue;
            }

            // "new List" and not "[op]": that would give Core a reference it must not have.
            requests.Add(new List<ElmApprovedOperation> { op });
            if (shareable)
            {
                open[tier] = requests[^1];
            }
        }

        return [.. requests.Select(static r => r.ToArray())];
    }

    /// <summary>
    /// Asks several values at once and records each as its own reply, all with one time. Anything short of every value
    /// answered cleanly ends shared requests for this connection; false then means the caller asks them one by one.
    /// </summary>
    private async Task<(List<SourceEvent> Events, bool Answered)> ExecuteBatchAsync(
        ElmApprovedOperation[] together, OriginElmClock segmentClock, long seq, CancellationToken cancellationToken)
    {
        byte[] asked = [.. together.Select(static o => o.ExpectedParameterId!.Value)];
        ElmApprovedOperation batch = ElmOperationPolicy.TryCreateBatch(asked)
            ?? throw new InvalidOperationException("These values cannot be asked together.");
        (ElmExchangeResult exchange, ElmResponseParseResult parsed) = await _session.ExecuteExchangeCoreAsync(
            batch, _session.Profile.IsCarReader ? CancellationToken.None : cancellationToken).ConfigureAwait(false);
        long ticks = segmentClock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);

        var answers = new List<(ElmParsedResponderPayload Responder, ImmutableArray<ObdBatchValue> Values)>();
        bool clean = parsed.Status == ElmResponseStatus.Ok;
        foreach (ElmParsedResponderPayload responder in clean ? parsed.Responders : [])
        {
            if (ObdMultiPid.TrySplit(responder.ApplicationPayload.AsSpan(), asked, out ImmutableArray<ObdBatchValue> values))
            {
                answers.Add((responder, values));
            }
            else
            {
                clean = false;
            }
        }

        bool complete = clean && asked.All(pid => answers.Any(a => a.Values.Any(v => v.ParameterId == pid)));
        var events = new List<SourceEvent>();
        long nextSeq = seq;
        if (!complete)
        {
            _session.StopBatching(parsed.Status != ElmResponseStatus.Ok ? $"A request for several values ended as {parsed.Status}."
                : clean ? "A reply to several values left some out." : "A reply to several values was refused or did not fit.");

            // The refused exchange stays as evidence. It is not an observation, and nothing is lost: each value is asked again.
            string transcript = parsed.RawTranscript.Length > 256 ? parsed.RawTranscript[..256] : parsed.RawTranscript;
            events.Add(new EvidenceEvent(
                new ClockTimestamp(1, ticks),
                new ObdRawEnvelopeV1(
                    ObdRawPayloadKind.CompleteApplicationPayload,
                    _session.Provenance.Verification,
                    sourceEcu: null,
                    batch.ExpectedService,
                    requestedParameter: null,
                    requestedFrame: null,
                    "elm-batch:refused",
                    [.. System.Text.Encoding.UTF8.GetBytes($"ELM-BATCH:{batch.WireCommand}:{parsed.Status}:{transcript}")]).Encode(),
                "obd/elm/raw",
                ++nextSeq));
            return (events, false);
        }

        foreach ((ElmParsedResponderPayload responder, ImmutableArray<ObdBatchValue> values) in answers)
        {
            foreach (ObdBatchValue value in values)
            {
                ElmApprovedOperation op = together.First(o => o.ExpectedParameterId == value.ParameterId);
                var single = new ElmParsedResponderPayload(
                    responder.SourceEcu, value.Payload, responder.IsIsoTpReassembled, responder.RawLines);
                events.Add(new RawObservationEvent(
                    new ClockTimestamp(1, ticks),
                    new ObdRawEnvelopeV1(
                        ObdRawPayloadKind.CompleteApplicationPayload,
                        _session.Provenance.Verification,
                        responder.SourceEcu,
                        op.ExpectedService,
                        op.ExpectedParameterId,
                        op.ExpectedFrame,
                        responder.IsIsoTpReassembled
                            ? $"elm-batch-isotp:{_session.ProtocolDescription}"
                            : $"elm-batch:{_session.ProtocolDescription}",
                        value.Payload).Encode(),
                    "obd/elm/raw",
                    ++nextSeq));
                _session.NoteBatchAnswer(op);
                EmitLiveObservation(op, exchange.ObservedUtc, ticks, single, parsed.RawTranscript);
            }
        }

        return (events, true);
    }

    /// <summary>Skips a value only when the car positively said it does not have it. An unanswered range is still asked.</summary>
    private bool IsWorthAsking(ElmApprovedOperation op)
    {
        if (op.ExpectedParameterId is not byte pid || _session.DiscoveredSupportedPids.Contains(pid))
        {
            return true;
        }

        byte rangeBase = (byte)((pid - 1) / 0x20 * 0x20);
        bool rangeAnswered = _session.DiscoveryObservations.Any(
            d => d.AdapterStatus == ElmResponseStatus.Ok && d.Operation.ExpectedParameterId == rangeBase);
        bool rangeDeclaredAbsent = rangeBase > 0 && !_session.DiscoveredSupportedPids.Contains(rangeBase)
            && !_session.DiscoveredSupportedPids.IsEmpty;
        return !rangeAnswered && !rangeDeclaredAbsent;
    }

    /// <summary>A stopped car reader ends the recording as failed. What was recorded before it is kept.</summary>
    private void ThrowIfReaderStopped()
    {
        if (_session.Profile.IsCarReader && _session.State == ElmAcquisitionState.Faulted)
        {
            throw new IOException(_session.LastError ?? "The car reader stopped.");
        }
    }

    private async Task<List<SourceEvent>> ExecuteAndBuildEventsAsync(
        ElmApprovedOperation op,
        OriginElmClock segmentClock,
        long seq,
        CancellationToken cancellationToken)
    {
        var events = new List<SourceEvent>();
        (ElmExchangeResult exchange, ElmResponseParseResult parseResult) =
            // CAR-71: a car is never left owing a reply. Stop takes effect between requests; the command timeout
            // still bounds the one that is running.
            await _session.ExecuteExchangeCoreAsync(op, _session.Profile.IsCarReader ? CancellationToken.None : cancellationToken).ConfigureAwait(false);
        DateTimeOffset observedUtc = exchange.ObservedUtc;
        _lastResponders = parseResult.Status == ElmResponseStatus.Ok ? parseResult.Responders : [];

        // F-R1: stamp the exchange when its reply (or timeout) was received, next to ObservedUtc, so that the
        // monotonic tick and the wall-clock observation describe the same instant. Stopwatch.Elapsed.Ticks counts
        // 100 ns units, so /10 yields microseconds (segment 1 is 1 MHz) without the overflow risk of ElapsedTicks * 1_000_000.
        long ticks = segmentClock.Elapsed.Ticks / (TimeSpan.TicksPerMillisecond / 1000);

        long nextSeq = seq;
        if (parseResult.Status == ElmResponseStatus.PartialWithAdapterError)
        {
            // R-F10: keep the valid responder data as raw evidence, tagged as partial, and record the adapter error
            // alongside it. No live observation is emitted, so charts and freshness never treat it as a clean reading.
            foreach (ElmParsedResponderPayload resp in parseResult.Responders)
            {
                OwnedBytes partialEnv = new ObdRawEnvelopeV1(
                    ObdRawPayloadKind.CompleteApplicationPayload,
                    _session.Provenance.Verification,
                    resp.SourceEcu,
                    op.ExpectedService,
                    op.ExpectedParameterId,
                    op.ExpectedFrame,
                    $"elm-adapter-partial:{_session.ProtocolDescription}",
                    resp.ApplicationPayload).Encode();
                events.Add(new RawObservationEvent(new ClockTimestamp(1, ticks), partialEnv, "obd/elm/raw", ++nextSeq));
            }

            events.Add(new QualityEvent(
                new ClockTimestamp(1, ticks),
                QualityKind.UnknownGap,
                "elm.acquisition.PartialWithAdapterError",
                knownCount: null,
                channel: "obd/elm/raw",
                sourceSequence: ++nextSeq));
            events.Add(FailedExchangeEvidence(_session.Provenance.Verification, op, parseResult.Status, parseResult.RawTranscript, ticks, ++nextSeq, "obd/elm/raw"));
            return events;
        }

        if (parseResult.Status == ElmResponseStatus.Ok)
        {
            foreach (ElmParsedResponderPayload resp in parseResult.Responders)
            {
                string transportCtx = resp.IsIsoTpReassembled
                    ? $"elm-isotp-reassembled:{_session.ProtocolDescription}"
                    : $"elm-adapter:{_session.ProtocolDescription}";
                OwnedBytes env = new ObdRawEnvelopeV1(
                    ObdRawPayloadKind.CompleteApplicationPayload,
                    _session.Provenance.Verification,
                    resp.SourceEcu,
                    op.ExpectedService,
                    op.ExpectedParameterId,
                    op.ExpectedFrame,
                    transportCtx,
                    resp.ApplicationPayload).Encode();

                events.Add(new RawObservationEvent(new ClockTimestamp(1, ticks), env, "obd/elm/raw", ++nextSeq));

                _storedCodesSeen |= op.ExpectedService == 0x03
                    && !ObdDtcParser.ParseObdResponse(resp.ApplicationPayload.AsSpan(), resp.SourceEcu, 0x03).Codes.IsDefaultOrEmpty;
                EmitLiveObservation(op, observedUtc, ticks, resp, parseResult.RawTranscript);
            }

            return events;
        }

        if (parseResult.Status is ElmResponseStatus.NoData or ElmResponseStatus.Timeout)
        {
            ObdRawPayloadKind kind = parseResult.Status == ElmResponseStatus.Timeout
                ? ObdRawPayloadKind.QueryTimeout
                : ObdRawPayloadKind.QueryNoResponse;
            OwnedBytes env = new ObdRawEnvelopeV1(
                kind,
                _session.Provenance.Verification,
                sourceEcu: null,
                op.ExpectedService,
                op.ExpectedParameterId,
                op.ExpectedFrame,
                $"elm-adapter:{parseResult.Status}",
                []).Encode();
            events.Add(new RawObservationEvent(new ClockTimestamp(1, ticks), env, "obd/elm/raw", ++nextSeq));

            _onObservation?.Invoke(new ElmAcquisitionObservation(
                op,
                observedUtc,
                ticks,
                SourceEcu: null,
                Measurement: null,
                Dtcs: [],
                parseResult.Status,
                parseResult.Status == ElmResponseStatus.Timeout ? DiagnosticQueryOutcome.Timeout : DiagnosticQueryOutcome.NoResponse,
                parseResult.RawTranscript,
                IsDurablyConfirmed: false,
                parseResult.ErrorDetail));
            return events;
        }

        if (parseResult.Status == ElmResponseStatus.Malformed)
        {
            // Persist malformed responder exchange verbatim as unparseable raw payload so replay preserves evidence
            // and reports the invalid reply without falsely alleging recorder-pipeline frame loss.
            string clipped = parseResult.RawTranscript.Length > 256
                ? parseResult.RawTranscript[..256]
                : parseResult.RawTranscript;
            byte[] malformedBytes = System.Text.Encoding.UTF8.GetBytes($"ELM-MALFORMED:{clipped}");
            OwnedBytes malformedEnv = new ObdRawEnvelopeV1(
                ObdRawPayloadKind.CompleteApplicationPayload,
                _session.Provenance.Verification,
                sourceEcu: null,
                op.ExpectedService,
                op.ExpectedParameterId,
                op.ExpectedFrame,
                "elm-adapter:Malformed",
                [.. malformedBytes]).Encode();
            events.Add(new EvidenceEvent(new ClockTimestamp(1, ticks), malformedEnv, "obd/elm/raw", ++nextSeq));

            _onObservation?.Invoke(new ElmAcquisitionObservation(
                op,
                observedUtc,
                ticks,
                SourceEcu: null,
                Measurement: null,
                Dtcs: [],
                parseResult.Status,
                DiagnosticQueryOutcome.MalformedResponse,
                parseResult.RawTranscript,
                IsDurablyConfirmed: false,
                parseResult.ErrorDetail));
            return events;
        }

        // Unrecovered transport/bus/adapter error: preserve unresolved loss in QualityEvent & report explicitly
        events.Add(new QualityEvent(
            new ClockTimestamp(1, ticks),
            QualityKind.UnknownGap,
            $"elm.acquisition.{parseResult.Status}",
            knownCount: null,
            channel: "obd/elm/raw",
            sourceSequence: ++nextSeq));
        events.Add(FailedExchangeEvidence(_session.Provenance.Verification, op, parseResult.Status, parseResult.RawTranscript, ticks, ++nextSeq, "obd/elm/raw"));
        _onObservation?.Invoke(new ElmAcquisitionObservation(
            op,
            observedUtc,
            ticks,
            SourceEcu: null,
            Measurement: null,
            Dtcs: [],
            parseResult.Status,
            DiagnosticQueryOutcome.MalformedResponse,
            parseResult.RawTranscript,
            IsDurablyConfirmed: false,
            parseResult.ErrorDetail));
        return events;
    }

    /// <summary>
    /// ADR 0003 (owner decision): a failed exchange's transcript, clipped to 256 chars, is persisted as evidence, never as an
    /// observation. The status is kept as text in the payload because a quality stage is an identifier.
    /// </summary>
    private static EvidenceEvent FailedExchangeEvidence(
        ProvenanceVerification verification,
        ElmApprovedOperation op, ElmResponseStatus status, string transcript, long ticks, long sequence, string channel)
    {
        string clipped = transcript.Length > 256 ? transcript[..256] : transcript;
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes($"ELM-TRANSCRIPT:{status}:{clipped}");
        OwnedBytes env = new ObdRawEnvelopeV1(
            ObdRawPayloadKind.CompleteApplicationPayload,
            verification,
            sourceEcu: null,
            op.ExpectedService,
            op.ExpectedParameterId,
            op.ExpectedFrame,
            $"elm-adapter:{status}",
            [.. bytes]).Encode();
        return new EvidenceEvent(new ClockTimestamp(1, ticks), env, channel, sequence);
    }

    private void EmitLiveObservation(
        ElmApprovedOperation op,
        DateTimeOffset observedUtc,
        long ticks,
        ElmParsedResponderPayload resp,
        string rawTranscript)
    {
        if (op.ExpectedService == 0x01 && op.ExpectedParameterId == 0x42 && resp.ApplicationPayload is [0x41, 0x42, var high, var low])
        {
            _session.NoteBattery(((high << 8) | low) / 1000.0);
        }

        ReadOnlySpan<byte> payload = resp.ApplicationPayload.AsSpan();
        if (op.ExpectedService is 0x03 or 0x07 or 0x0A)
        {
            MarkNewCodes(ObdDtcParser.ParseObdResponse(payload, resp.SourceEcu, op.ExpectedService), ticks);
        }
        else if (op.ExpectedService == 0x01 && op.ExpectedParameterId == 0x01)
        {
            MarkLampChange(resp.SourceEcu, payload, ticks);
        }

        if (_onObservation is null)
        {
            return;
        }

        if (op.ExpectedService is 0x03 or 0x07 or 0x0A)
        {
            ObdDtcParseResult dtcRes = ObdDtcParser.ParseObdResponse(payload, resp.SourceEcu, op.ExpectedService);
            _onObservation.Invoke(new ElmAcquisitionObservation(
                op,
                observedUtc,
                ticks,
                resp.SourceEcu,
                Measurement: null,
                dtcRes.Codes,
                ElmResponseStatus.Ok,
                dtcRes.QueryOutcome,
                rawTranscript,
                IsDurablyConfirmed: false,
                dtcRes.ErrorDetail));
            return;
        }

        if (op.ExpectedService is 0x01 or 0x02)
        {
            if (op.ExpectedParameterId is byte o2 && ObdOxygenSensorReading.IsOxygenSensorPid(o2)
                && ObdOxygenSensorReading.TryParse(payload, resp.SourceEcu, out ObdOxygenSensorReading? sensor, out _, out _,
                    null, op.ExpectedService, o2, op.ExpectedFrame))
            {
                // The live screen shows one number: the ratio for a wide-range sensor, otherwise the voltage.
                bool ratio = sensor!.EquivalenceRatioLambda.HasValue;
                _onObservation.Invoke(new ElmAcquisitionObservation(
                    op,
                    observedUtc,
                    ticks,
                    resp.SourceEcu,
                    new DecodedDiagnosticMeasurement(
                        $"obd.o2_sensor_0x{o2:X2}",
                        DiagnosticEntityKind.PhysicalSensor,
                        resp.SourceEcu,
                        sensor.ServiceId,
                        o2,
                        sensor.FrameNumber,
                        CapabilityAvailability.Supported,
                        SampleValidity.Valid,
                        ratio ? "lambda" : "V",
                        ratio ? sensor.EquivalenceRatioLambda : sensor.VoltageVolts,
                        sensor.RawResponseHex,
                        ObdOxygenSensorReading.DecoderId,
                        ObdOxygenSensorReading.DecoderVersion,
                        ObdPidCatalog.DefinitionVersion,
                        FailureReason: null,
                        DiagnosticQueryOutcome.PositiveResponse,
                        sensor.EvidenceReference),
                    Dtcs: [],
                    ElmResponseStatus.Ok,
                    DiagnosticQueryOutcome.PositiveResponse,
                    rawTranscript,
                    IsDurablyConfirmed: false));
                return;
            }

            DecodedDiagnosticMeasurement decoded = ObdPidDecoder.DecodeResponse(
                payload,
                resp.SourceEcu,
                supportedPidMask: null,
                expectedPid: op.ExpectedParameterId,
                expectedService: op.ExpectedService,
                expectedFrame: op.ExpectedFrame);
            _onObservation.Invoke(new ElmAcquisitionObservation(
                op,
                observedUtc,
                ticks,
                resp.SourceEcu,
                decoded,
                Dtcs: [],
                ElmResponseStatus.Ok,
                decoded.QueryOutcome,
                rawTranscript,
                IsDurablyConfirmed: false,
                decoded.FailureReason));
        }
    }
}
