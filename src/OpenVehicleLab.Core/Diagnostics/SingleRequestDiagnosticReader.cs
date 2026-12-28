namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// SB14 offline model of a future single-transceiver diagnostic reader. Pure and in memory: it talks only to
/// <see cref="SyntheticDiagnosticResponder"/>, never to a port or transport, and has no transmit primitive.
/// <list type="bullet">
/// <item>At most one request is outstanding. Each has a finite deadline on the injected <see cref="IElmClock"/>.
/// The request stays outstanding (its response window open) until that deadline even after the target's reply has
/// completed the exchange, because a functional request can draw replies from several ECUs. Those replies are still
/// classified, and no new request can overlap them.</item>
/// <item>Every reply is fully decoded (service, PID, exact length, content) before anything is written. A reply
/// completes the exchange only when it comes from the named target and answers the request. A valid reply from another
/// named ECU is evidence for that ECU only; a malformed one is evidence for nobody.</item>
/// <item>A well-formed response-pending reply (7F service 78) from the target keeps the exchange open under a bounded
/// extended deadline (<see cref="ActiveReadLimits.MaxExtendedDeadline"/>). It is not a failure.</item>
/// <item>A second reply from the same ECU inside one response window shows that the first may have been stale. The
/// exchange (for the target) becomes <see cref="ActiveReadExchangeStatus.Ambiguous"/> and the first reply's value and
/// ledger evidence are withdrawn.</item>
/// <item>Correlation does not rest on elapsed time. Replies carry no request token, so no quiet period can prove that a
/// late reply is gone. After a timeout the (ECU, service, PID) is poisoned: it is not requested again, and any matching
/// reply from that ECU is ambiguous and gives no value or evidence, however late. <see cref="Resynchronise"/> starts a
/// new epoch and lifts the poison; the caller asserts the bus is quiet. The quiet period stays as an extra, configurable
/// filter for requests to any PID and is never the proof.</item>
/// <item>Replies too long for one classic CAN frame are refused; flow control is never sent.</item>
/// <item>Everything is bounded by <see cref="ActiveReadLimits"/>. At a limit new requests are refused, replies that cannot
/// be kept are counted, and <see cref="IsComplete"/> turns false. Nothing is lost silently.</item>
/// </list>
/// Time advances only when the caller reads it: deadlines are applied on <see cref="Poll"/>, <see cref="TryBegin"/>
/// and <see cref="Receive"/>. A reply received at or after the deadline is late.
/// </summary>
internal sealed class SingleRequestDiagnosticReader
{
    private readonly IElmClock _clock;
    private readonly ActiveReadPlanValidator _validator;
    private readonly SyntheticDiagnosticResponder _responder;
    private readonly ActiveReadCapabilityLedger _ledger;
    private readonly TimeSpan _quietPeriodAfterTimeout;
    private readonly ActiveReadLimits _limits;
    private readonly List<ActiveReadExchange> _exchanges = [];
    private readonly List<ActiveReadReplyRecord> _replies = [];
    private readonly List<ActiveReadRefusal> _refusals = [];

    // Poisoned keys and the exchange that timed out on each. Bounded by the exchange limit.
    private readonly Dictionary<(ResponderId Responder, byte Service, byte Parameter), long> _poisoned = [];

    // A negative reply names a service but no PID, so it is ambiguous if any PID of that service is poisoned.
    private readonly Dictionary<(ResponderId Responder, byte Service), long> _poisonedServices = [];

    // Named responders that have replied inside the open response window, with the ledger write their reply made.
    private readonly Dictionary<ResponderId, ActiveReadLedgerReceipt?> _window = [];
    private long _arrivals;
    private long? _lastTimedOutSequence;
    private TimeSpan _quietUntil;

    public SingleRequestDiagnosticReader(
        IElmClock clock,
        ActiveReadPlanValidator validator,
        SyntheticDiagnosticResponder responder,
        ActiveReadCapabilityLedger ledger,
        TimeSpan quietPeriodAfterTimeout,
        ActiveReadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(responder);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentOutOfRangeException.ThrowIfLessThan(quietPeriodAfterTimeout, TimeSpan.Zero);
        _limits = limits ?? new ActiveReadLimits();
        _limits.Validate();
        _clock = clock;
        _validator = validator;
        _responder = responder;
        _ledger = ledger;
        _quietPeriodAfterTimeout = quietPeriodAfterTimeout;
    }

    /// <summary>The exchange whose response window is open, whether or not its target has replied yet.</summary>
    public ActiveReadExchange? Outstanding { get; private set; }

    public IReadOnlyList<ActiveReadExchange> Exchanges => _exchanges;

    public IReadOnlyList<ActiveReadReplyRecord> Replies => _replies;

    public IReadOnlyList<ActiveReadRefusal> Refusals => _refusals;

    /// <summary>Correlation epoch, starting at 1. Only <see cref="Resynchronise"/> advances it.</summary>
    public long Epoch { get; private set; } = 1;

    /// <summary>Replies that could not be kept (log or response window full). They gave no evidence.</summary>
    public int DroppedReplyCount { get; private set; }

    /// <summary>Refusals returned to the caller but not kept in <see cref="Refusals"/> because it was full.</summary>
    public int DroppedRefusalCount { get; private set; }

    /// <summary>Requests refused because a capacity (exchanges, replies or the responder outbox) was reached.</summary>
    public int CapacityRefusalCount { get; private set; }

    /// <summary>False once any capacity dropped or refused something, here or in the ledger. A run that is not complete says so.</summary>
    public bool IsComplete =>
        DroppedReplyCount == 0 && DroppedRefusalCount == 0 && CapacityRefusalCount == 0 && _ledger.IsComplete;

    public ActiveReadExchange GetExchange(long sequence)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sequence, _exchanges.Count);
        return _exchanges[(int)(sequence - 1)];
    }

    /// <summary>Applies the deadline of the outstanding request, if it has passed.</summary>
    public void Poll() => ExpireIfDue();

    /// <summary>
    /// Starts a new correlation epoch and lifts every poison left by a timeout. The caller asserts that no reply to an
    /// earlier request can still arrive (for example after an adapter reset); the reader cannot know that. Refused while
    /// a request is outstanding.
    /// </summary>
    /// <returns>True if a new epoch started.</returns>
    public bool Resynchronise()
    {
        ExpireIfDue();
        if (Outstanding is not null)
        {
            return false;
        }

        _poisoned.Clear();
        _poisonedServices.Clear();
        Epoch++;
        return true;
    }

    public ActiveReadBeginResult TryBegin(ActiveReadOperation operation, ResponderId target, TimeSpan deadline)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ExpireIfDue();
        TimeSpan now = _clock.Elapsed;

        if (Outstanding is not null)
        {
            return Refused(new ActiveReadRefusal(ActiveReadRefusalReason.RequestOutstanding,
                $"Exchange #{Outstanding.Sequence} keeps its response window open until {Outstanding.DeadlineElapsed}; one request at a time.",
                operation, target));
        }

        if (_lastTimedOutSequence is long timedOut && now < _quietUntil)
        {
            return Refused(new ActiveReadRefusal(ActiveReadRefusalReason.QuietPeriod,
                $"Exchange #{timedOut} timed out; new requests are refused until {_quietUntil} (configured quiet period, an extra filter only).",
                operation, target));
        }

        if (_exchanges.Count >= _limits.MaxExchanges || _replies.Count >= _limits.MaxReplies)
        {
            CapacityRefusalCount++;
            return Refused(new ActiveReadRefusal(ActiveReadRefusalReason.CapacityExhausted,
                $"Reader capacity reached ({_exchanges.Count} of {_limits.MaxExchanges} exchanges, {_replies.Count} of {_limits.MaxReplies} replies); the run is incomplete.",
                operation, target));
        }

        ActiveReadPlanValidation validation = _validator.Validate(operation, target, deadline, _ledger);
        if (validation.Refusal is not null)
        {
            return Refused(validation.Refusal);
        }

        ActiveReadPlan plan = validation.Plan!;
        if (_poisoned.TryGetValue((plan.Target, operation.Service, operation.Parameter), out long poisonedBy))
        {
            return Refused(new ActiveReadRefusal(ActiveReadRefusalReason.PoisonedAfterTimeout,
                $"Exchange #{poisonedBy} timed out on {plan.Target} {operation}; a reply to it could still arrive and be mistaken for a new one. "
                + "Not requested again until Resynchronise() starts a new epoch.",
                operation, target));
        }

        ActiveReadRefusal? responderRefusal = _responder.Accept(plan);
        if (responderRefusal is not null)
        {
            if (responderRefusal.Reason == ActiveReadRefusalReason.CapacityExhausted)
            {
                CapacityRefusalCount++;
            }

            return Refused(responderRefusal);
        }

        var exchange = new ActiveReadExchange(
            _exchanges.Count + 1,
            plan,
            now,
            now + plan.Deadline,
            ActiveReadExchangeStatus.Pending,
            CompletedElapsed: null,
            Measurement: null,
            SupportBitmap: null,
            FailureReason: null,
            ResponsePendingCount: 0,
            Epoch);
        _exchanges.Add(exchange);
        _window.Clear();
        Outstanding = exchange;
        return new ActiveReadBeginResult(exchange, null);
    }

    public ActiveReadReplyRecord Receive(SyntheticReply reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ExpireIfDue();
        TimeSpan now = _clock.Elapsed;
        long order = ++_arrivals;
        ReadOnlySpan<byte> payload = reply.Payload.AsSpan();
        string rawHex = LogHex(payload);

        if (_replies.Count >= _limits.MaxReplies)
        {
            return Dropped(order, reply, rawHex, now, $"Reply log is full ({_limits.MaxReplies}); the reply was not kept and gives no evidence.");
        }

        ActiveReadExchange? current = Outstanding;
        if (current is null && _lastTimedOutSequence is long timedOut && now < _quietUntil)
        {
            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.LateAfterTimeout, null,
                $"Arrived after exchange #{timedOut} timed out, inside the quiet period; never attached to any request.");
        }

        if (TryFindPoison(reply.From, payload, out long poisonedBy))
        {
            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.AmbiguousAfterTimeout, null,
                $"Matches what {reply.From} could still send for exchange #{poisonedBy}, which timed out; it cannot be told from a stale reply. "
                + "No value and no evidence until Resynchronise().");
        }

        if (current is null)
        {
            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.Unsolicited, null,
                "No request outstanding; not attached.");
        }

        ActiveReadPlan plan = current.Plan;
        ActiveReadReplyInterpretation interpretation = ActiveReadReplyInterpreter.Interpret(plan, reply.From, payload, order);
        if (interpretation.Kind == ActiveReadReplyKind.Unrelated)
        {
            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.Unrelated, null,
                $"{interpretation.Reason} Exchange #{current.Sequence}.");
        }

        if (reply.From.IsUnknown)
        {
            if (interpretation.Kind == ActiveReadReplyKind.ValidPositive)
            {
                _ledger.RecordUnknownPositive(plan.Operation.Service, plan.Operation.Parameter);
            }

            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.UnknownResponder, null,
                interpretation.Kind == ActiveReadReplyKind.ValidPositive
                    ? "Responder is unknown; counted separately and never attached to a named ECU."
                    : $"Responder is unknown and the reply is not a valid answer ({interpretation.Kind}); not counted.");
        }

        if (interpretation.Kind == ActiveReadReplyKind.ResponsePending && !_window.ContainsKey(reply.From))
        {
            return HandlePending(current, reply, rawHex, order, now);
        }

        return HandleReply(current, reply, interpretation, rawHex, order, now);
    }

    private ActiveReadReplyRecord HandlePending(ActiveReadExchange current, SyntheticReply reply, string rawHex, long order, TimeSpan now)
    {
        ActiveReadPlan plan = current.Plan;
        if (reply.From != plan.Target)
        {
            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.ResponsePending, null,
                $"Response pending from {reply.From}, but exchange #{current.Sequence} targets {plan.Target}; ignored.");
        }

        // Never longer than the bound, and never shorter than the request's own deadline.
        TimeSpan bound = plan.Deadline > _limits.MaxExtendedDeadline ? plan.Deadline : _limits.MaxExtendedDeadline;
        TimeSpan limit = current.StartedElapsed + bound;
        TimeSpan proposed = now + plan.Deadline;
        TimeSpan newDeadline = proposed < limit ? proposed : limit;
        ActiveReadExchange extended = current with
        {
            DeadlineElapsed = newDeadline > current.DeadlineElapsed ? newDeadline : current.DeadlineElapsed,
            ResponsePendingCount = current.ResponsePendingCount + 1,
        };
        Replace(extended);
        return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.ResponsePending, null,
            $"{plan.Target} is still working on exchange #{current.Sequence}; deadline now {extended.DeadlineElapsed} (never beyond {limit}).");
    }

    private ActiveReadReplyRecord HandleReply(
        ActiveReadExchange current,
        SyntheticReply reply,
        ActiveReadReplyInterpretation interpretation,
        string rawHex,
        long order,
        TimeSpan now)
    {
        ActiveReadPlan plan = current.Plan;
        ResponderId from = reply.From;
        bool isTarget = from == plan.Target;

        if (_window.TryGetValue(from, out ActiveReadLedgerReceipt? prior))
        {
            if (prior is not null)
            {
                _ledger.Withdraw(prior);
            }

            _window[from] = null;
            if (!isTarget)
            {
                return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.DuplicateFromResponder, null,
                    $"Second reply from {from} in the window of exchange #{current.Sequence}; its earlier evidence is withdrawn and nothing is counted.");
            }

            if (current.Status != ActiveReadExchangeStatus.Ambiguous)
            {
                Complete(current, ActiveReadExchangeStatus.Ambiguous, current.CompletedElapsed ?? now, null, null,
                    $"A second reply from {plan.Target} arrived at {now}; the first may have been stale, so its value and evidence are withdrawn.");
            }

            return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.DuplicateFromTarget, null,
                $"Exchange #{current.Sequence} already has a reply from {plan.Target}; this second reply makes it ambiguous and is not attached.");
        }

        if (_window.Count >= _limits.MaxRespondersPerWindow)
        {
            return Dropped(order, reply, rawHex, now,
                $"Response window already tracks {_limits.MaxRespondersPerWindow} responders; the reply was not kept and gives no evidence.");
        }

        return isTarget
            ? CompleteTarget(current, reply, interpretation, rawHex, order, now)
            : RecordOtherResponder(current, reply, interpretation, rawHex, order, now);
    }

    private ActiveReadReplyRecord CompleteTarget(
        ActiveReadExchange current,
        SyntheticReply reply,
        ActiveReadReplyInterpretation interpretation,
        string rawHex,
        long order,
        TimeSpan now)
    {
        ActiveReadPlan plan = current.Plan;
        byte service = plan.Operation.Service;
        byte pid = plan.Operation.Parameter;
        ActiveReadLedgerReceipt? receipt;
        ActiveReadReplyDisposition disposition = ActiveReadReplyDisposition.Attached;

        switch (interpretation.Kind)
        {
            case ActiveReadReplyKind.MultiFrame:
                receipt = _ledger.RecordFailure(plan.Target, service, pid, order);
                Complete(current, ActiveReadExchangeStatus.MultiFrameRefused, now, null, null, interpretation.Reason);
                disposition = ActiveReadReplyDisposition.MultiFrameRefused;
                break;

            case ActiveReadReplyKind.ValidPositive when interpretation.BitmapMask is uint mask:
                receipt = _ledger.RecordDeclaration(plan.Target, interpretation.BitmapService, interpretation.BitmapRangeBase, mask, order);
                Complete(current, ActiveReadExchangeStatus.PositiveResponse, now, null, mask, null);
                break;

            case ActiveReadReplyKind.ValidPositive:
                receipt = _ledger.RecordPositive(plan.Target, service, pid, order);
                Complete(current, ActiveReadExchangeStatus.PositiveResponse, now, interpretation.Measurement, null, null);
                break;

            case ActiveReadReplyKind.Negative:
                receipt = _ledger.RecordFailure(plan.Target, service, pid, order);
                Complete(current, ActiveReadExchangeStatus.NegativeResponse, now, interpretation.Measurement, null, interpretation.Reason);
                break;

            default:
                receipt = _ledger.RecordFailure(plan.Target, service, pid, order);
                Complete(current, ActiveReadExchangeStatus.MalformedResponse, now, interpretation.Measurement, null, interpretation.Reason);
                break;
        }

        _window[plan.Target] = receipt;
        return Log(order, reply, rawHex, now, disposition, current.Sequence,
            disposition == ActiveReadReplyDisposition.MultiFrameRefused ? interpretation.Reason : $"Matched exchange #{current.Sequence}.");
    }

    private ActiveReadReplyRecord RecordOtherResponder(
        ActiveReadExchange current,
        SyntheticReply reply,
        ActiveReadReplyInterpretation interpretation,
        string rawHex,
        long order,
        TimeSpan now)
    {
        ActiveReadPlan plan = current.Plan;
        ActiveReadLedgerReceipt? receipt = null;
        string reason;

        if (interpretation.Kind == ActiveReadReplyKind.ValidPositive)
        {
            receipt = interpretation.BitmapMask is uint mask
                ? _ledger.RecordDeclaration(reply.From, interpretation.BitmapService, interpretation.BitmapRangeBase, mask, order)
                : _ledger.RecordPositive(reply.From, plan.Operation.Service, plan.Operation.Parameter, order);
            reason = $"Reply from {reply.From}, but exchange #{current.Sequence} targets {plan.Target}; kept as that responder's evidence only.";
        }
        else
        {
            reason = $"Reply from {reply.From}, but exchange #{current.Sequence} targets {plan.Target}; not a valid answer ({interpretation.Kind}), so not evidence for anyone.";
        }

        _window[reply.From] = receipt;
        return Log(order, reply, rawHex, now, ActiveReadReplyDisposition.WrongResponder, null, reason);
    }

    private bool TryFindPoison(ResponderId from, ReadOnlySpan<byte> payload, out long exchangeSequence)
    {
        exchangeSequence = 0;
        if (from.IsUnknown || payload.Length < 2 || (_poisoned.Count == 0 && _poisonedServices.Count == 0))
        {
            return false;
        }

        if (payload[0] == 0x7F)
        {
            return _poisonedServices.TryGetValue((from, payload[1]), out exchangeSequence);
        }

        return (payload[0] & 0x40) != 0
            && _poisoned.TryGetValue((from, (byte)(payload[0] - 0x40), payload[1]), out exchangeSequence);
    }

    private void ExpireIfDue()
    {
        ActiveReadExchange? current = Outstanding;
        if (current is null || _clock.Elapsed < current.DeadlineElapsed)
        {
            return;
        }

        Outstanding = null;
        _window.Clear();
        if (current.Status != ActiveReadExchangeStatus.Pending)
        {
            return;
        }

        ActiveReadPlan plan = current.Plan;
        _ledger.RecordFailure(plan.Target, plan.Operation.Service, plan.Operation.Parameter, null);
        string pending = current.ResponsePendingCount > 0 ? $" after {current.ResponsePendingCount} response-pending reply(ies)" : string.Empty;
        Complete(current, ActiveReadExchangeStatus.Timeout, current.DeadlineElapsed, null, null,
            $"No matching reply from {plan.Target} before the deadline at {current.DeadlineElapsed}{pending}.");
        _lastTimedOutSequence = current.Sequence;
        _quietUntil = current.DeadlineElapsed + _quietPeriodAfterTimeout;
        _poisoned[(plan.Target, plan.Operation.Service, plan.Operation.Parameter)] = current.Sequence;
        _poisonedServices[(plan.Target, plan.Operation.Service)] = current.Sequence;
    }

    private void Complete(
        ActiveReadExchange current,
        ActiveReadExchangeStatus status,
        TimeSpan completedElapsed,
        DecodedDiagnosticMeasurement? measurement,
        uint? supportBitmap,
        string? failureReason) =>
        Replace(current with
        {
            Status = status,
            CompletedElapsed = completedElapsed,
            Measurement = measurement,
            SupportBitmap = supportBitmap,
            FailureReason = failureReason,
        });

    // A timeout clears Outstanding in ExpireIfDue; a reply-completed exchange keeps its window open until the deadline.
    private void Replace(ActiveReadExchange updated)
    {
        _exchanges[(int)(updated.Sequence - 1)] = updated;
        if (Outstanding is not null && Outstanding.Sequence == updated.Sequence)
        {
            Outstanding = updated;
        }
    }

    private ActiveReadBeginResult Refused(ActiveReadRefusal refusal)
    {
        if (_refusals.Count < _limits.MaxRefusals)
        {
            _refusals.Add(refusal);
        }
        else
        {
            DroppedRefusalCount++;
        }

        return new ActiveReadBeginResult(null, refusal);
    }

    private string LogHex(ReadOnlySpan<byte> payload) =>
        payload.Length <= _limits.MaxLoggedReplyBytes
            ? Convert.ToHexString(payload)
            : $"{Convert.ToHexString(payload[.._limits.MaxLoggedReplyBytes])}...(+{payload.Length - _limits.MaxLoggedReplyBytes} bytes)";

    /// <summary>A reply that cannot be kept. It is counted and returned to the caller but never stored or used as evidence.</summary>
    private ActiveReadReplyRecord Dropped(long order, SyntheticReply reply, string rawHex, TimeSpan now, string reason)
    {
        DroppedReplyCount++;
        return new ActiveReadReplyRecord(order, reply.From, rawHex, now, ActiveReadReplyDisposition.DroppedAtCapacity, null, reason);
    }

    private ActiveReadReplyRecord Log(
        long order,
        SyntheticReply reply,
        string rawHex,
        TimeSpan now,
        ActiveReadReplyDisposition disposition,
        long? exchangeSequence,
        string reason)
    {
        var record = new ActiveReadReplyRecord(order, reply.From, rawHex, now, disposition, exchangeSequence, reason);
        _replies.Add(record);
        return record;
    }
}
