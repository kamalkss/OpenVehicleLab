using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Single-owner ELM/STN acquisition controller managing connection, strict allowlisted initialization,
/// capability discovery, finite operation timeouts, exclusive transport access, and safe cleanup.
/// Never auto-reconnects or retries indefinitely.
/// </summary>
public sealed class ElmAcquisitionSession : IAsyncDisposable
{
    private readonly SemaphoreSlim _transportLock = new(1, 1);
    private readonly TimeSpan _commandTimeout;

    /// <summary>Clock-elapsed instant when the last command finished writing (T02 stage 2).</summary>
    public TimeSpan LastWriteCompleteElapsed { get; private set; }

    /// <summary>Clock-elapsed instant when the last reply prompt was read (T02 stage 4).</summary>
    public TimeSpan LastReplyCompleteElapsed { get; private set; }

    /// <summary>Half-width of the last exchange's nominal sample time: (stage 4 - stage 2) / 2 (D-RT1-1 Option A).</summary>
    public TimeSpan LastExchangeHalfWidth => (LastReplyCompleteElapsed - LastWriteCompleteElapsed) / 2;

    /// <summary>Immutable projection of the last completed ELM/STN exchange, or <c>null</c> if none has completed.</summary>
    public ElmExchangeResult? LastExchangeResult { get; private set; }

    /// <summary>Clock used for exchange stamps and the owed-reply window (T01 seam).</summary>
    public IElmClock Clock { get; }

    private IElmTextTransport? _transport;
    private CarBroadcastLink? _broadcasts;
    // One frame reader per transport connection: retains bytes after a prompt so no reply is dropped (N1).
    private ElmFrameReader _frameReader = new();
    private ElmAcquisitionState _state = ElmAcquisitionState.Disconnected;
    private bool _disposed;

    // T04 / N2: a command whose reply was not fully read (timeout or cancel) leaves the reply "owed".
    // While owed, nothing is written: the late reply is drained first, so it cannot be attributed to the next command.
    private bool _replyOwed;
    private TimeSpan _owedSinceElapsed;

    /// <summary>Late replies consumed during resynchronisation and discarded (never attributed to another command).</summary>
    public int LateRepliesDiscarded { get; private set; }

    // Requests that got no complete answer through a generic adapter. Cleared only by connecting again.
    private readonly HashSet<string> _unanswered = new(StringComparer.Ordinal);

    /// <summary>A live value that stops answering is given up after this many clear "no data" replies in a row (D-14).</summary>
    public const int MaxConsecutiveMisses = 3;

    private const int MaxDamagedRetries = 2;

    // Live values the car lists or that have answered, with their misses and damaged replies in a row. Only these are
    // ever repeated.
    private readonly Dictionary<string, int> _misses = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _damaged = new(StringComparer.Ordinal);

    // Mode 06 results are laid out for CAN. Reading a K-line answer that way would make up values.
    internal bool IsBlocked(ElmApprovedOperation operation) =>
        _unanswered.Contains(operation.WireCommand) || (IsKLine && operation.ExpectedService == 0x06);

    /// <summary>The least quiet time between a K-line reply and the next question, so an old module is never flooded.</summary>
    private static readonly TimeSpan KLineSpacing = TimeSpan.FromMilliseconds(150);

    /// <summary>A K-line wake-up alone can take over five seconds.</summary>
    private static readonly TimeSpan KLineReplyTimeout = TimeSpan.FromSeconds(12);

    private TimeSpan? _lastKLineReply;

    private ElmApprovedOperation? ActiveProtocol => _detectedProtocol ?? Profile.Car?.ProtocolCommand;

    private bool IsKLine =>
        ActiveProtocol == ElmOperationPolicy.AtProtocolKwpFast || ActiveProtocol == ElmOperationPolicy.AtProtocolIso9141;

    private bool IsCan250 =>
        ActiveProtocol == ElmOperationPolicy.AtProtocolCan11At250 || ActiveProtocol == ElmOperationPolicy.AtProtocolCan29At250;

    internal TimeSpan ReplyTimeout => IsKLine && _commandTimeout < KLineReplyTimeout ? KLineReplyTimeout : _commandTimeout;

    internal TimeSpan CarSpacing => _pacer.MinimumSpacing;

    // CAR-51. A count is used only after the same number of modules answered several times, and is checked again
    // now and then, because too low a number can leave a module's reply unread.
    private const int SteadyRepliesNeeded = 3;
    private const int RecheckEvery = 20;
    private readonly Dictionary<string, (int Count, int Times, int Bytes)> _replyCounts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _noReplyCount = new(StringComparer.Ordinal);

    private bool _useReplyCount;

    internal bool UseReplyCount
    {
        get => _useReplyCount && !IsKLine;
        set => _useReplyCount = value;
    }

    private readonly RequestPacer _pacer = new();
    private TimeSpan? _lastCarRequest;

    private bool IsCommercialCarLink => Profile.IsCarReader && Profile.IsGenericAdapter;

    internal bool CanBatch => IsCommercialCarLink && Profile.UseMultiPidRequests && !IsKLine && BatchingStoppedReason is null;

    /// <summary>Requests that carried several values, in this connection.</summary>
    public int BatchedRequests { get; private set; }

    /// <summary>Why several values are no longer asked together, or null.</summary>
    public string? BatchingStoppedReason { get; private set; }

    /// <summary>How often the app slowed down because replies slowed.</summary>
    public int SlowdownCount => _pacer.Backoffs;

    /// <summary>What the app did by itself on this connection, in sentences for the adapter report.</summary>
    public ImmutableArray<string> LinkNotes
    {
        get
        {
            var notes = ImmutableArray.CreateBuilder<string>();
            if (BatchedRequests > 0)
            {
                notes.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Several values in one question: {BatchedRequests} questions."));
            }

            if (BatchingStoppedReason is { } reason)
            {
                notes.Add($"Went back to one value in a question. {reason}");
            }

            if (SlowdownCount > 0)
            {
                notes.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Slowed down because replies slowed: {SlowdownCount} time(s)."));
            }

            return notes.ToImmutable();
        }
    }

    private bool _voltageUnanswered;

    /// <summary>
    /// The newest voltage of the car's supply, from the adapter or from a module, and how many there have been. For
    /// watching the battery while reading; the recording holds each reading itself.
    /// </summary>
    public (double Volts, int Number)? BatteryReading { get; private set; }

    internal void NoteBattery(double volts) => BatteryReading = (volts, (BatteryReading?.Number ?? 0) + 1);

    /// <summary>
    /// Asks a commercial adapter for its own voltage and returns what it wrote, or null when it is not asked: our own
    /// reader has no such command, and an adapter that once did not answer is not asked again.
    /// </summary>
    internal async Task<string?> ReadAdapterVoltageAsync(CancellationToken cancellationToken)
    {
        if (!IsCommercialCarLink || _voltageUnanswered)
        {
            return null;
        }

        await _transportLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_transport is null || _state == ElmAcquisitionState.Faulted)
            {
                return null;
            }

            try
            {
                (string reply, _) = await WriteAndReadRawLockedAsync(ElmOperationPolicy.AtReadVoltage, cancellationToken).ConfigureAwait(false);
                return reply.Trim('\r', '\n', ' ');
            }
            catch (TimeoutException)
            {
                _voltageUnanswered = true;
                return string.Empty;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException or ElmResyncFailedException)
            {
                LastError = $"The connection to the adapter was lost: {ex.Message}";
                SetState(ElmAcquisitionState.Faulted);
                await DisposeTransportLockedAsync().ConfigureAwait(false);
                throw new IOException(LastError, ex);
            }
        }
        finally
        {
            _transportLock.Release();
        }
    }

    internal void StopBatching(string reason) => BatchingStoppedReason ??= reason;

    /// <summary>A value that came in a shared reply has answered, like one that came on its own.</summary>
    internal void NoteBatchAnswer(ElmApprovedOperation operation)
    {
        _misses[operation.WireCommand] = 0;
        _damaged.Remove(operation.WireCommand);
    }

    private int ReplyCountFor(ElmApprovedOperation operation) =>
        UseReplyCount && Profile.UseReplyCounts && Profile.IsGenericAdapter && ElmOperationPolicy.TakesReplyCount(operation)
        && !_noReplyCount.Contains(operation.WireCommand)
        && _replyCounts.TryGetValue(operation.WireCommand, out (int Count, int Times, int Bytes) seen)
        && seen.Times >= SteadyRepliesNeeded && seen.Times % RecheckEvery != 0
            ? seen.Count
            : 0;

    /// <summary>
    /// Learns how many modules answer a current value. Returns false when a counted request got anything but the same
    /// kind of answer as before; that request is then asked the normal way until the next connection (CAR-70).
    /// </summary>
    private bool NoteReplyCount(ElmApprovedOperation operation, int asked, ElmResponseParseResult parsed)
    {
        string command = operation.WireCommand;
        bool positive = parsed.Status == ElmResponseStatus.Ok && parsed.Responders.All(r =>
            !r.IsIsoTpReassembled && r.ApplicationPayload.Length > 2 && r.ApplicationPayload[0] == 0x41
            && r.ApplicationPayload[1] == operation.ExpectedParameterId);
        int count = positive ? parsed.Responders.Length : 0;
        int bytes = positive ? parsed.Responders.Sum(static r => r.ApplicationPayload.Length) : 0;
        _replyCounts.TryGetValue(command, out (int Count, int Times, int Bytes) seen);
        bool usable = asked == 0 || (count == asked && bytes == seen.Bytes);
        if (!usable)
        {
            _noReplyCount.Add(command);
        }

        _replyCounts[command] = count is 1 or 2
            ? (count, seen.Count == count && seen.Bytes == bytes ? seen.Times + 1 : 1, bytes)
            : (0, 0, 0);
        return usable;
    }

    /// <summary>Clock reading at which this connection's evidence timeline (clock segment 1) starts.</summary>
    internal TimeSpan TimelineOrigin { get; private set; }

    public ElmAcquisitionSession(
        ElmSourceProvenance provenance,
        string sourceId = "ovl.acquisition.elm-simulator",
        string scenarioId = "elm-synthetic-acquisition",
        string clockKind = "synthetic-elm-monotonic",
        TimeSpan? commandTimeout = null,
        IElmClock? clock = null)
        : this(
            ElmConnectionProfile.CreateGeneric(
                provenance ?? throw new ArgumentNullException(nameof(provenance)), sourceId, scenarioId, clockKind, commandTimeout),
            clock)
    {
    }

    public ElmAcquisitionSession(ElmConnectionProfile profile, IElmClock? clock = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if ((profile.RecordBroadcasts || profile.ListenOnly) && (!profile.IsCarReader || profile.IsGenericAdapter))
        {
            throw new ArgumentException("Only our own car reader can pass on broadcasts.", nameof(profile));
        }

        if (profile.ListenOnly && !profile.RecordBroadcasts)
        {
            throw new ArgumentException("A connection that only listens must record broadcasts.", nameof(profile));
        }

        Profile = profile;
        Clock = clock ?? new StopwatchElmClock();
        _commandTimeout = profile.CommandTimeout;
    }

    public ElmConnectionProfile Profile { get; }

    private ElmApprovedOperation? _detectedProtocol;

    /// <summary>Origin of every exchange recorded through this session. Fixed for the session.</summary>
    public ElmSourceProvenance Provenance => Profile.Provenance;

    public ElmAcquisitionState State => _state;
    public string SourceId => Profile.SourceId;
    public string ScenarioId => Profile.ScenarioId;
    public string ClockKind => Profile.ClockKind;
    public string AdapterIdentity { get; private set; } = "(disconnected)";
    public string ProtocolDescription { get; private set; } = "Unknown";
    public ImmutableArray<ElmAcquisitionObservation> DiscoveryObservations { get; private set; } = [];
    public ImmutableHashSet<byte> DiscoveredSupportedPids { get; private set; } = [];
    public string? LastError { get; private set; }

    public event Action<ElmAcquisitionState>? StateChanged;

    public async Task ConnectAsync(IElmTextTransport transport, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!await _transportLock.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Another acquisition operation already owns the transport.");
        }

        try
        {
            if (_state != ElmAcquisitionState.Disconnected && _state != ElmAcquisitionState.Faulted)
            {
                throw new InvalidOperationException($"Cannot connect while session state is '{_state}'.");
            }

            try
            {
                SetState(ElmAcquisitionState.Connecting);
                _broadcasts = Profile.IsCarReader && !Profile.IsGenericAdapter ? new CarBroadcastLink(transport) : null;
                _transport = _broadcasts ?? transport;
                _frameReader = new ElmFrameReader();
                _replyOwed = false;
                LastExchangeResult = null;
                LastError = null;
                _unanswered.Clear();
                _misses.Clear();
                _damaged.Clear();
                _replyCounts.Clear();
                _noReplyCount.Clear();
                BatchedRequests = 0;
                BatchingStoppedReason = null;
                BatteryReading = null;
                _detectedProtocol = null;
                _voltageUnanswered = false;
                _lastCarRequest = null;
                _lastKLineReply = null;
                AdapterIdentity = "(initializing)";
                ProtocolDescription = "Negotiating";

                // 1. Fixed reviewed ELM/STN initialization sequence
                foreach (ElmApprovedOperation initOp in Profile.InitializationSequence)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string reply;
                    try
                    {
                        (reply, _) = await WriteAndReadRawLockedAsync(initOp, cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException ex) when (Profile.IsCarReader && initOp == ElmOperationPolicy.AtReset)
                    {
                        throw new InvalidOperationException(Profile.IsGenericAdapter
                            ? "The adapter did not answer. Check that it is powered, and plugged in or in range."
                            : "The board did not answer. Check that it is the car reader; the listen-only board does not answer here.", ex);
                    }

                    if (initOp == ElmOperationPolicy.AtReset)
                    {
                        string[] lines = reply.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                        string idLine = lines.LastOrDefault(l => !l.Trim().Equals("ATZ", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "ELM/STN Adapter";
                        AdapterIdentity = idLine;
                    }
                    else if (initOp == ElmOperationPolicy.AtDescribeProtocolNumber)
                    {
                        string[] lines = reply.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                        ProtocolDescription = lines.LastOrDefault(l => !l.Trim().Equals("ATDPN", StringComparison.OrdinalIgnoreCase))?.Trim() ?? "AUTO";
                    }

                    if (Profile.IsCarReader)
                    {
                        if (reply.Contains("CAN ERROR", StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException(
                                await ExplainCarFailureLockedAsync(ElmResponseStatus.CanError, cancellationToken).ConfigureAwait(false));
                        }

                        if (Profile.IsGenericAdapter)
                        {
                            RequireAdapterReply(initOp, reply);
                        }
                        else
                        {
                            RequireCarReaderReply(initOp, reply);
                        }
                    }
                }

                if (Profile.DetectsProtocol)
                {
                    await DetectProtocolLockedAsync(cancellationToken).ConfigureAwait(false);
                }

                // 2. Supported parameter discovery (0100, 0120, 0140)
                var discoveredPids = ImmutableHashSet.CreateBuilder<byte>();
                var discList = ImmutableArray.CreateBuilder<ElmAcquisitionObservation>();

                // T06: discovery and recording are stamped on one timeline that starts here, so ticks never go back.
                TimelineOrigin = Clock.Elapsed;
                foreach (ElmApprovedOperation discOp in Profile.ListenOnly ? [] : ElmOperationPolicy.DiscoveryOperations)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (string rawReply, _) = await WriteAndReadRawLockedAsync(discOp, cancellationToken).ConfigureAwait(false);
                    ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(discOp, rawReply, IsKLine);
                    long replyTicksUs = (LastReplyCompleteElapsed - TimelineOrigin).Ticks / (TimeSpan.TicksPerMillisecond / 1000);
                    DateTimeOffset stampedUtc = DateTimeOffset.UtcNow;
                    if (parsed.Status != ElmResponseStatus.Ok)
                    {
                        if (Profile.IsCarReader && (discOp == ElmOperationPolicy.Discovery0100 || IsReaderFault(parsed.Status)))
                        {
                            throw new InvalidOperationException(
                                await ExplainCarFailureLockedAsync(parsed.Status, cancellationToken).ConfigureAwait(false));
                        }

                        // T06 / N6: a failed or absent discovery reply is evidence too (a responder that did not answer), not silence.
                        discList.Add(new ElmAcquisitionObservation(
                            discOp,
                            stampedUtc,
                            replyTicksUs,
                            SourceEcu: null,
                            Measurement: null,
                            Dtcs: [],
                            parsed.Status,
                            DiscoveryOutcomeFor(parsed.Status),
                            parsed.RawTranscript,
                            IsDurablyConfirmed: false,
                            parsed.ErrorDetail));
                        continue;
                    }

                    if (parsed.Status == ElmResponseStatus.Ok)
                    {
                        foreach (ElmParsedResponderPayload resp in parsed.Responders)
                        {
                            byte[] bytes = resp.ApplicationPayload.ToArray();
                            if (ObdPidDecoder.TryParseSupportedPidBitmap(bytes, out _, out byte rangeBase, out uint mask, out _))
                            {
                                for (int bit = 0; bit < 32; bit++)
                                {
                                    if ((mask & (1U << (31 - bit))) != 0)
                                    {
                                        discoveredPids.Add((byte)(rangeBase + 1 + bit));
                                    }
                                }
                            }

                            discList.Add(new ElmAcquisitionObservation(
                                discOp,
                                stampedUtc,
                                replyTicksUs,
                                resp.SourceEcu,
                                Measurement: null,
                                Dtcs: [],
                                ElmResponseStatus.Ok,
                                DiagnosticQueryOutcome.PositiveResponse,
                                Convert.ToHexString(bytes),
                                IsDurablyConfirmed: false));
                        }
                    }
                }

                DiscoveredSupportedPids = discoveredPids.ToImmutable();
                DiscoveryObservations = discList.ToImmutable();
                SetState(ElmAcquisitionState.Ready);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LastError = ex.Message;
                SetState(ElmAcquisitionState.Faulted);
                await DisposeTransportLockedAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _transportLock.Release();
        }
    }

    public ElmObservationSource CreateRecordingSource(
        IEnumerable<ElmApprovedOperation> polledOperations,
        TimeSpan pollInterval,
        int maxCycles,
        Action<ElmAcquisitionObservation>? onObservation,
        CancellationToken stopToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != ElmAcquisitionState.Ready || _transport is null)
        {
            throw new InvalidOperationException($"Acquisition session must be Ready before starting recording (current state: '{_state}').");
        }

        if (Profile.ListenOnly)
        {
            throw new InvalidOperationException("This connection only listens. It cannot ask the car for values.");
        }

        SetState(ElmAcquisitionState.Recording);
        return new ElmObservationSource(this, polledOperations, pollInterval, maxCycles, onObservation, stopToken);
    }

    /// <summary>Records broadcasts for a fixed time without asking the car anything (CAR-27).</summary>
    public ElmObservationSource CreateListeningSource(TimeSpan duration, CancellationToken stopToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        if (!Profile.ListenOnly)
        {
            throw new InvalidOperationException("This connection was not opened for listening only.");
        }

        if (_state != ElmAcquisitionState.Ready || _transport is null)
        {
            throw new InvalidOperationException($"Acquisition session must be Ready before starting recording (current state: '{_state}').");
        }

        SetState(ElmAcquisitionState.Recording);
        return new ElmObservationSource(this, duration, stopToken);
    }

    /// <summary>Most broadcasts that waited in the app at once during the current or last recording.</summary>
    public int PeakQueuedBroadcasts => _broadcasts?.PeakQueued ?? 0;

    internal CarBroadcastLink? Broadcasts => _broadcasts;

    /// <summary>Switches our reader's broadcasts on or off. A refusal or a lost link ends the connection.</summary>
    internal async Task SetBroadcastsAsync(bool on)
    {
        ElmApprovedOperation operation = on ? ElmOperationPolicy.ReaderBroadcastsOn : ElmOperationPolicy.ReaderBroadcastsOff;
        string text = await AskReaderAsync(operation, beforeAsking: on ? _broadcasts!.BeginCapture : null).ConfigureAwait(false);
        if (text != "OK")
        {
            await StopReaderAsync(text == "?"
                ? "The car reader's firmware is too old to record broadcasts. Use matching app and firmware versions."
                : null).ConfigureAwait(false);
        }
    }

    /// <summary>Notices a reader that stopped while only listening, when no question would show it.</summary>
    internal async Task CheckReaderStillListensAsync()
    {
        string text = await AskReaderAsync(ElmOperationPolicy.ReaderStatus, beforeAsking: null).ConfigureAwait(false);
        if (!text.StartsWith("STATE LISTEN ", StringComparison.Ordinal))
        {
            await StopReaderAsync(message: null).ConfigureAwait(false);
        }
    }

    // Not cancellable: like a question to the car, the reader is never left owing a reply (CAR-71).
    private async Task<string> AskReaderAsync(ElmApprovedOperation operation, Action? beforeAsking)
    {
        await _transportLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_transport is null || _state == ElmAcquisitionState.Faulted)
            {
                throw new IOException(LastError ?? "The car reader is not connected.");
            }

            try
            {
                beforeAsking?.Invoke();
                (string reply, _) = await WriteAndReadRawLockedAsync(operation, CancellationToken.None).ConfigureAwait(false);
                return reply.Trim('\r', '\n', ' ');
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException or ElmResyncFailedException)
            {
                LastError = $"The connection to the car reader was lost: {ex.Message}";
                SetState(ElmAcquisitionState.Faulted);
                await DisposeTransportLockedAsync().ConfigureAwait(false);
                throw new IOException(LastError, ex);
            }
        }
        finally
        {
            _transportLock.Release();
        }
    }

    private async Task StopReaderAsync(string? message)
    {
        await _transportLock.WaitAsync().ConfigureAwait(false);
        try
        {
            LastError = message
                ?? (_transport is null ? LastError : await ExplainCarFailureLockedAsync(ElmResponseStatus.CanError, CancellationToken.None).ConfigureAwait(false));
            SetState(ElmAcquisitionState.Faulted);
            await DisposeTransportLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _transportLock.Release();
        }

        throw new IOException(LastError ?? "The car reader stopped.");
    }

    public async Task DisconnectAsync()
    {
        if (_state == ElmAcquisitionState.Recording)
        {
            throw new InvalidOperationException("Stop active recording before disconnecting transport.");
        }

        await _transportLock.WaitAsync().ConfigureAwait(false);
        try
        {
            SetState(ElmAcquisitionState.Stopping);
            await DisposeTransportLockedAsync().ConfigureAwait(false);
            AdapterIdentity = "(disconnected)";
            ProtocolDescription = "Disconnected";
            DiscoveredSupportedPids = [];
            DiscoveryObservations = [];
            LastExchangeResult = null;
            SetState(ElmAcquisitionState.Disconnected);
        }
        finally
        {
            _transportLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _transportLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await DisposeTransportLockedAsync().ConfigureAwait(false);
            SetState(ElmAcquisitionState.Disconnected);
        }
        finally
        {
            _transportLock.Release();
            _transportLock.Dispose();
        }
    }

    internal void NotifyRecordingSourceDisposed()
    {
        if (!_disposed && _state == ElmAcquisitionState.Recording)
        {
            SetState(_transport is null ? ElmAcquisitionState.Disconnected : ElmAcquisitionState.Ready);
        }
    }

    /// <summary>
    /// Executes one approved read-only ELM/STN diagnostic operation and returns an immutable
    /// <see cref="ElmExchangeResult"/> with ADR 0003 timing, responder projections, quality status,
    /// raw context, and <c>null</c> committed reference (unpersisted).
    /// </summary>
    public async Task<ElmExchangeResult> ExecuteExchangeAsync(
        ElmApprovedOperation operation,
        CancellationToken cancellationToken = default)
    {
        (ElmExchangeResult exchange, _) = await ExecuteExchangeCoreAsync(operation, cancellationToken).ConfigureAwait(false);
        return exchange;
    }

    internal async Task<(ElmResponseParseResult Result, DateTimeOffset ObservedUtc)> ExecuteApprovedCommandAsync(
        ElmApprovedOperation operation,
        CancellationToken cancellationToken)
    {
        (ElmExchangeResult exchange, ElmResponseParseResult parseResult) =
            await ExecuteExchangeCoreAsync(operation, cancellationToken).ConfigureAwait(false);
        return (parseResult, exchange.ObservedUtc);
    }

    internal async Task<(ElmExchangeResult Exchange, ElmResponseParseResult ParseResult)> ExecuteExchangeCoreAsync(
        ElmApprovedOperation operation,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(operation);
        if (!ElmOperationPolicy.IsApproved(operation))
        {
            throw new InvalidOperationException($"Command '{operation.WireCommand}' violates ElmOperationPolicy allowlist.");
        }

        bool batch = ElmOperationPolicy.IsBatch(operation);
        if (batch && !IsCommercialCarLink)
        {
            throw new InvalidOperationException("Several values are asked at once only through a commercial adapter.");
        }

        await _transportLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            LastExchangeResult = null;
            if (_transport is null || _state is ElmAcquisitionState.Disconnected or ElmAcquisitionState.Faulted)
            {
                TimeSpan now = Clock.Elapsed;
                var notConnected = new ElmResponseParseResult(ElmResponseStatus.UnableToConnect, [], string.Empty, "Transport is not connected.");
                var exchange = ElmExchangeResult.FromParseResult(operation, DateTimeOffset.UtcNow, new ElmExchangeTiming(now, now), notConnected, ProtocolDescription);
                LastExchangeResult = exchange;
                return (exchange, notConnected);
            }

            if (IsBlocked(operation))
            {
                TimeSpan now = Clock.Elapsed;
                var blocked = new ElmResponseParseResult(
                    ElmResponseStatus.Stopped, [], string.Empty,
                    _unanswered.Contains(operation.WireCommand)
                        ? "Not asked: this request got no complete answer before."
                        : "Not asked: this value is not read over K-line.");
                var exchange = ElmExchangeResult.FromParseResult(operation, DateTimeOffset.UtcNow, new ElmExchangeTiming(now, now), blocked, ProtocolDescription);
                LastExchangeResult = exchange;
                return (exchange, blocked);
            }

            try
            {
                bool paced = IsCommercialCarLink && !operation.IsAdapterConfig;
                if (paced)
                {
                    if (_lastCarRequest is { } last && _pacer.MinimumSpacing - (Clock.Elapsed - last) is var rest && rest > TimeSpan.Zero)
                    {
                        await Task.Delay(rest, cancellationToken).ConfigureAwait(false);
                    }

                    _lastCarRequest = Clock.Elapsed;
                }

                int replyCount = ReplyCountFor(operation);
                (string raw, ElmExchangeTiming timing) = await WriteAndReadRawLockedAsync(operation, cancellationToken, replyCount).ConfigureAwait(false);
                if (replyCount > 0 && raw.Trim() == "?")
                {
                    // The adapter did not understand the digit, so nothing went to the car: ask the normal way now.
                    _noReplyCount.Add(operation.WireCommand);
                    replyCount = 0;
                    (raw, timing) = await WriteAndReadRawLockedAsync(operation, cancellationToken).ConfigureAwait(false);
                }

                ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(operation, raw, IsKLine);
                if (paced)
                {
                    // One frame out, one for each reply line, and one to ask for the rest of each long reply.
                    int frames = 1 + raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Length
                        + parsed.Responders.Count(static r => r.IsIsoTpReassembled);
                    // The pace is a share of a 500 kbit/s bus, so a frame on a 250 kbit/s bus counts twice.
                    _pacer.Note(timing.ReplyCompleteElapsed - timing.WriteCompleteElapsed, IsCan250 ? frames * 2 : frames);
                }

                if (batch)
                {
                    BatchedRequests++;
                }

                // A counted request that failed does not count against the value: the digit may be the reason (D-21).
                bool usable = !batch && NoteReplyCount(operation, replyCount, parsed);
                if (Profile.IsGenericAdapter && usable)
                {
                    parsed = NoteAnswer(operation, parsed);
                }

                var exchange = ElmExchangeResult.FromParseResult(operation, DateTimeOffset.UtcNow, timing, parsed, ProtocolDescription);
                LastExchangeResult = exchange;

                if (Profile.IsCarReader && IsReaderFault(parsed.Status))
                {
                    // The reader has gone silent and stays silent until it is reset: stop here, never retry on its behalf.
                    LastError = await ExplainCarFailureLockedAsync(parsed.Status, cancellationToken).ConfigureAwait(false);
                    SetState(ElmAcquisitionState.Faulted);
                    await DisposeTransportLockedAsync().ConfigureAwait(false);
                }

                return (exchange, parsed);
            }
            catch (Exception ex) when (Profile.IsCarReader && ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                LastError = $"The connection to the {(Profile.IsGenericAdapter ? "adapter" : "car reader")} was lost: {ex.Message}";
                SetState(ElmAcquisitionState.Faulted);
                await DisposeTransportLockedAsync().ConfigureAwait(false);
                throw new IOException(LastError, ex);
            }
            catch (TimeoutException ex)
            {
                // A shared request that got no answer says nothing about any one of its values.
                if (Profile.IsGenericAdapter && !batch)
                {
                    _unanswered.Add(operation.WireCommand);
                }

                TimeSpan now = Clock.Elapsed;
                var timeoutResult = new ElmResponseParseResult(ElmResponseStatus.Timeout, [], string.Empty, ex.Message);
                var exchange = ElmExchangeResult.FromParseResult(operation, DateTimeOffset.UtcNow, new ElmExchangeTiming(now, now), timeoutResult, ProtocolDescription);
                LastExchangeResult = exchange;
                return (exchange, timeoutResult);
            }
            catch (ElmResyncFailedException ex)
            {
                // The adapter stream can no longer be correlated with commands: fail closed.
                LastError = ex.Message;
                SetState(ElmAcquisitionState.Faulted);
                await DisposeTransportLockedAsync().ConfigureAwait(false);
                TimeSpan now = Clock.Elapsed;
                var protocolError = new ElmResponseParseResult(ElmResponseStatus.ProtocolError, [], string.Empty, ex.Message);
                var exchange = ElmExchangeResult.FromParseResult(operation, DateTimeOffset.UtcNow, new ElmExchangeTiming(now, now), protocolError, ProtocolDescription);
                LastExchangeResult = exchange;
                return (exchange, protocolError);
            }
        }
        finally
        {
            _transportLock.Release();
        }
    }

    /// <summary>
    /// ADR 0004 point 8 through a generic adapter: an unanswered request is not repeated. The exceptions (point 12) are
    /// a live value the car lists, or one that has already answered: after a clear "NO DATA" it is dropped at
    /// <see cref="MaxConsecutiveMisses"/> misses in a row, and a listed one survives
    /// <see cref="MaxDamagedRetries"/> damaged replies in a row. Never after a timeout or an empty reply.
    /// </summary>
    private ElmResponseParseResult NoteAnswer(ElmApprovedOperation operation, ElmResponseParseResult parsed)
    {
        string command = operation.WireCommand;
        if (parsed.Status == ElmResponseStatus.Ok && operation.ExpectedService == 0x01)
        {
            _misses[command] = 0;
            _damaged.Remove(command);
            return parsed;
        }

        if (parsed.Status is not (ElmResponseStatus.NoData or ElmResponseStatus.Malformed or ElmResponseStatus.Timeout))
        {
            return parsed;
        }

        bool listed = operation is { ExpectedService: 0x01, ExpectedParameterId: byte pid } && DiscoveredSupportedPids.Contains(pid);
        if (parsed.Status == ElmResponseStatus.Malformed && listed)
        {
            int damaged = _damaged.GetValueOrDefault(command) + 1;
            _damaged[command] = damaged;
            if (damaged <= MaxDamagedRetries)
            {
                return parsed;
            }

            _unanswered.Add(command);
            return parsed with { ErrorDetail = $"Damaged reply {damaged} times in a row; not asked again until you reconnect." };
        }

        bool clearNoData = parsed.Status == ElmResponseStatus.NoData
            && parsed.RawTranscript.Contains("NO DATA", StringComparison.OrdinalIgnoreCase);
        bool answered = _misses.TryGetValue(command, out int misses);
        if (clearNoData && (answered || listed))
        {
            _misses[command] = ++misses;
            if (misses < MaxConsecutiveMisses)
            {
                return parsed;
            }

            _unanswered.Add(command);
            return parsed with { ErrorDetail = $"No data {misses} times in a row; not asked again until you reconnect." };
        }

        _unanswered.Add(command);
        return parsed;
    }

    private static bool IsReaderFault(ElmResponseStatus status) =>
        status is ElmResponseStatus.CanError or ElmResponseStatus.BusInitError or ElmResponseStatus.UnableToConnect
            or ElmResponseStatus.AdapterReset;

    /// <summary>
    /// Tries the profile's protocol settings in order, one question each, and keeps the first that answers (ADR 0006 and
    /// ADR 0007). The adapter's own search is never used, so no setting outside this list is tried.
    /// </summary>
    private async Task DetectProtocolLockedAsync(CancellationToken cancellationToken)
    {
        foreach (ElmApprovedOperation protocol in Profile.ProtocolCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _detectedProtocol = null;
            (string selected, _) = await WriteAndReadRawLockedAsync(protocol, cancellationToken).ConfigureAwait(false);
            RequireAdapterReply(protocol, selected);
            _detectedProtocol = protocol;

            string reply;
            try
            {
                (reply, _) = await WriteAndReadRawLockedAsync(ElmOperationPolicy.Discovery0100, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                continue; // The late reply is thrown away before the next setting is chosen.
            }

            ElmResponseParseResult parsed = ElmResponseParser.ParseDiagnosticExchange(ElmOperationPolicy.Discovery0100, reply, IsKLine);
            if (parsed.Status == ElmResponseStatus.AdapterReset)
            {
                throw new InvalidOperationException(
                    await ExplainCarFailureLockedAsync(parsed.Status, cancellationToken).ConfigureAwait(false));
            }

            if (parsed.Status == ElmResponseStatus.Ok
                && parsed.Responders.Any(static r => r.ApplicationPayload is [0x41, 0x00, _, _, _, _, ..]))
            {
                (string described, _) = await WriteAndReadRawLockedAsync(ElmOperationPolicy.AtDescribeProtocolNumber, cancellationToken).ConfigureAwait(false);
                RequireAdapterReply(ElmOperationPolicy.AtDescribeProtocolNumber, described);
                ProtocolDescription = described.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[^1].Trim();
                return;
            }
        }

        _detectedProtocol = null;
        throw new InvalidOperationException(
            Profile.ProtocolCandidates.Contains(ElmOperationPolicy.AtProtocolIso9141)
                ? "No answer on CAN (500 or 250 kbit/s) or K-line. Check that the ignition is on and the adapter is plugged in fully."
                : "No answer on CAN 500 kbit/s, 11-bit or 29-bit. Check that the ignition is on. The car may use another speed or K-line, which this interface does not try.");
    }

    /// <summary>A clone that refuses a setup step would give replies the app cannot trust, so the connection stops.</summary>
    private void RequireAdapterReply(ElmApprovedOperation operation, string reply)
    {
        if (operation == ElmOperationPolicy.AtReset)
        {
            return;
        }

        string text = reply.Replace('\n', '\r').Trim('\r', ' ').Split('\r')[^1].Trim();
        bool accepted = operation == ElmOperationPolicy.AtDescribeProtocolNumber
            ? text.TrimStart('A') == ActiveProtocol!.WireCommand[^1..]
            : text == "OK";
        if (!accepted)
        {
            throw new InvalidOperationException($"The adapter did not accept setup step {operation.WireCommand}. It may be a limited clone.");
        }
    }

    /// <summary>A car connection continues only with our own firmware, holding exactly this app's approved read table.</summary>
    private void RequireCarReaderReply(ElmApprovedOperation operation, string reply)
    {
        string text = reply.Replace('\n', '\r').Trim('\r', ' ');
        if (operation == ElmOperationPolicy.AtReset)
        {
            // OVL-CAR-READER 1 TABLE <8 hex digits> ACTIVE <0|1> FLOW <0|1>
            // The chip's own start-up text may still be waiting in front of it, so only the last line counts.
            string[] parts = text.Split('\r')[^1].Split(' ');
            if (parts is not ["OVL-CAR-READER", "1", "TABLE", { Length: 8 }, "ACTIVE", "0" or "1", "FLOW", "0" or "1"])
            {
                throw new InvalidOperationException("The board on this port is not an OpenVehicleLab car reader. Nothing was sent to the car.");
            }

            if (parts[3] != CarReadTable.Checksum.ToString("X8", System.Globalization.CultureInfo.InvariantCulture))
            {
                throw new InvalidOperationException("The car reader holds a different list of approved requests than this app. Use matching app and firmware versions.");
            }

            if (parts[5] != "1" && !Profile.ListenOnly)
            {
                throw new InvalidOperationException("This car reader firmware is built to listen only, so it cannot ask the car for values.");
            }

            return;
        }

        string expected = operation == ElmOperationPolicy.AtDescribeProtocolNumber
            ? (Profile.Car!.ProtocolCommand == ElmOperationPolicy.AtProtocolCan29 ? "7" : "6")
            : "OK";
        if (text != expected)
        {
            throw new InvalidOperationException($"The car reader answered '{(text.Length > 40 ? text[..40] : text)}' to setup step {operation.WireCommand}; expected '{expected}'.");
        }
    }

    /// <summary>Turns a refused question into a plain reason, using the reader's own status line when it still answers.</summary>
    private async Task<string> ExplainCarFailureLockedAsync(ElmResponseStatus status, CancellationToken cancellationToken)
    {
        if (status == ElmResponseStatus.NoData)
        {
            return "No module in the car answered. Check that the ignition is on and the right car is selected.";
        }

        if (status == ElmResponseStatus.AdapterReset)
        {
            return "The adapter restarted or reported a power problem, so its setup is lost. Check the socket and the battery, then connect again.";
        }

        if (Profile.IsGenericAdapter)
        {
            return $"The adapter reported a problem on the car's network ({status}). Check the ignition and the selected car.";
        }

        string detail;
        try
        {
            (string reply, _) = await WriteAndReadRawLockedAsync(ElmOperationPolicy.ReaderStatus, cancellationToken).ConfigureAwait(false);
            detail = reply.Trim('\r', '\n', ' ');
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or ElmResyncFailedException)
        {
            return $"The car reader stopped ({status}) and did not give a reason.";
        }

        string reason =
            detail.Contains("BUS-ERROR", StringComparison.Ordinal) ? "it saw errors on the car's network, for example a wrong connection or speed"
            : detail.Contains("BUS-START", StringComparison.Ordinal) ? "its CAN controller did not start"
            : detail.Contains("FRAMES-LOST", StringComparison.Ordinal) ? "it lost messages because the network was too busy"
            : detail.Contains("TX-FAILED", StringComparison.Ordinal) ? "its request could not be sent on the car's network"
            : detail.Contains("ARM-OFF", StringComparison.Ordinal) || detail.Contains("ARM 0", StringComparison.Ordinal) ? "its ARM switch is off"
            : detail.Contains("HOST-LOST", StringComparison.Ordinal) ? "it lost the USB connection"
            : $"of an unexpected reason ({status})";
        return $"The car reader stopped because {reason}. Fix the cause, then connect again.";
    }

    /// <summary>Maps a failed discovery reply's adapter status to a query outcome for the evidence record (T06).</summary>
    private static DiagnosticQueryOutcome DiscoveryOutcomeFor(ElmResponseStatus status) => status switch
    {
        ElmResponseStatus.NoData => DiagnosticQueryOutcome.NoResponse,
        ElmResponseStatus.Timeout => DiagnosticQueryOutcome.Timeout,
        ElmResponseStatus.Malformed => DiagnosticQueryOutcome.MalformedResponse,
        _ => DiagnosticQueryOutcome.NoResponse,
    };

    private async Task<(string RawText, ElmExchangeTiming Timing)> WriteAndReadRawLockedAsync(
        ElmApprovedOperation operation,
        CancellationToken cancellationToken,
        int replyCount = 0)
    {
        IElmTextTransport transport = _transport ?? throw new InvalidOperationException("Transport is null.");

        // Never write while a previous reply is still owed (N2).
        if (_replyOwed)
        {
            await DrainOwedReplyLockedAsync(transport, cancellationToken).ConfigureAwait(false);
        }

        bool slowLine = IsKLine && !operation.IsAdapterConfig;
        if (slowLine && _lastKLineReply is { } last && KLineSpacing - (Clock.Elapsed - last) is var rest && rest > TimeSpan.Zero)
        {
            await Task.Delay(rest, cancellationToken).ConfigureAwait(false);
        }

        TimeSpan limit = ReplyTimeout;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(limit);

        try
        {
            _replyOwed = true;
            await transport.WriteCommandAsync(
                operation.WireCommand + (replyCount > 0 ? replyCount.ToString(System.Globalization.CultureInfo.InvariantCulture) : "") + "\r",
                timeoutCts.Token).ConfigureAwait(false);
            TimeSpan writeComplete = Clock.Elapsed;
            ElmFrameReadResult frame = await _frameReader.ReadFrameAsync(transport, timeoutCts.Token).ConfigureAwait(false);
            TimeSpan replyComplete = Clock.Elapsed;
            if (!frame.PromptReceived)
            {
                throw new IOException(frame.Error ?? "Failed reading ELM/STN prompt.");
            }

            _replyOwed = false;
            if (slowLine)
            {
                _lastKLineReply = replyComplete;
            }

            // Reject backward clock intervals (t4 < t2) rather than fabricating or reporting a negative half-width.
            if (replyComplete < writeComplete)
            {
                throw new InvalidOperationException(
                    $"Exchange clock moved backward: reply-complete t4 ({replyComplete}) is earlier than write-complete t2 ({writeComplete}).");
            }

            // T02 (F-R1): stamps for the last exchange. Nominal sample time is reply-complete (Option A, D-RT1-1);
            // the half-width (reply-complete - write-complete) / 2 bounds the uncertainty of that nominal time.
            var timing = new ElmExchangeTiming(writeComplete, replyComplete);
            LastWriteCompleteElapsed = writeComplete;
            LastReplyCompleteElapsed = replyComplete;
            return (frame.Text, timing);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            // The reply stays owed: it may still arrive. Record when the owed window started.
            _owedSinceElapsed = Clock.Elapsed;
            throw new TimeoutException($"ELM/STN operation '{operation.WireCommand}' exceeded {limit.TotalSeconds:0.#}s deadline.");
        }
        catch (OperationCanceledException)
        {
            // Caller cancelled while a reply may still be in flight: record owed window start so any late reply
            // is drained and invalidated before a subsequent command can be written.
            _owedSinceElapsed = Clock.Elapsed;
            throw;
        }
    }

    /// <summary>
    /// Reads and discards the late reply of an earlier command within one command-timeout window measured from when
    /// that command timed out. Success clears the owed state; expiry (or EOF) is a resync failure and faults the session.
    /// </summary>
    private async Task DrainOwedReplyLockedAsync(IElmTextTransport transport, CancellationToken cancellationToken)
    {
        TimeSpan remaining = ReplyTimeout - (Clock.Elapsed - _owedSinceElapsed);
        if (remaining < TimeSpan.Zero)
        {
            remaining = TimeSpan.Zero;
        }

        using var drainCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // A window that already closed must fail without reading: a late chunk that arrives now is not owed to anyone.
        if (remaining <= TimeSpan.Zero)
        {
            throw new ElmResyncFailedException(
                $"Owed reply did not complete within {ReplyTimeout.TotalSeconds:0.#}s of its timeout; resync failed.");
        }

        drainCts.CancelAfter(remaining);

        try
        {
            ElmFrameReadResult frame = await _frameReader.ReadFrameAsync(transport, drainCts.Token).ConfigureAwait(false);
            if (frame.PromptReceived)
            {
                _replyOwed = false;
                LateRepliesDiscarded++;
                return;
            }

            throw new ElmResyncFailedException("Transport ended before the owed reply completed; resync failed.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && drainCts.IsCancellationRequested)
        {
            throw new ElmResyncFailedException(
                $"Owed reply did not complete within {ReplyTimeout.TotalSeconds:0.#}s of its timeout; resync failed.");
        }
    }

    private sealed class ElmResyncFailedException(string message) : Exception(message);

    private async Task DisposeTransportLockedAsync()
    {
        if (_transport is not null)
        {
            IElmTextTransport t = _transport;
            _transport = null;
            await t.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void SetState(ElmAcquisitionState next)
    {
        _state = next;
        StateChanged?.Invoke(next);
    }
}
