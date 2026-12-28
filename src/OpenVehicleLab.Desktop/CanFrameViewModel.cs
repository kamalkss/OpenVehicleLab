using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using OpenVehicleLab.Adapters.Wire;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.Acquisition;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// Read-only view model for the raw CAN frame view. It owns one projection at a time, cancels pending work when a
/// new load starts, and discards results of obsolete loads. Failure keeps the previous committed projection visible.
/// It never opens a serial port; the physical mode is permanently locked.
/// </summary>
public sealed partial class CanFrameViewModel : IDisposable
{
    public const int PageSize = 50;

    private readonly Func<string, string, CancellationToken, Task<CanFrameProjection>> _opener;
    private readonly Func<string, CancellationToken, Task<string>> _recorder;
    private readonly Func<string, string, CanFrameProjectionOptions, CancellationToken, Task<CanFrameProjection>> _partOpener;
    private readonly int _blockSize;
    private readonly PassiveCanMonitorController _captureController;
    private readonly SynchronizationContext? _callerSyncContext;
    private readonly object _gate = new();
    private CancellationTokenSource? _pending;
    private long _generation;
    private CanFrameProjection? _projection;
    private Dictionary<CanFrameKey, CanFrameKeySummary> _keysByKey = [];
    private (string Workspace, string SessionId)? _activeKey;
    private (string Workspace, string SessionId)? _loadedKey;
    private PassiveCanMonitorSnapshot _captureSnapshot;
    private bool _disposed;

    public CanFrameViewModel()
        : this(
            static (workspace, session, ct) => DesktopSessionService.OpenCanFramesReadOnlyAsync(workspace, session, options: null, ct),
            static (workspace, ct) => DesktopSessionService.RecordSyntheticCanSessionAsync(workspace, ct))
    {
    }

    internal CanFrameViewModel(Func<string, string, CancellationToken, Task<CanFrameProjection>> opener)
        : this(opener, static (workspace, ct) => DesktopSessionService.RecordSyntheticCanSessionAsync(workspace, ct))
    {
    }

    internal CanFrameViewModel(
        Func<string, string, CancellationToken, Task<CanFrameProjection>> opener,
        Func<string, CancellationToken, Task<string>> recorder,
        PassiveCanMonitorController? captureController = null,
        Func<string, string, CanFrameProjectionOptions, CancellationToken, Task<CanFrameProjection>>? partOpener = null,
        int blockSize = CanFrameProjectionOptions.DefaultMaxRetainedRows)
    {
        _blockSize = blockSize;
        ArgumentNullException.ThrowIfNull(opener);
        ArgumentNullException.ThrowIfNull(recorder);
        _opener = opener;
        _recorder = recorder;
        _partOpener = partOpener
            ?? (static (workspace, session, options, ct) => DesktopSessionService.OpenCanFramesReadOnlyAsync(workspace, session, options, ct));
        _callerSyncContext = SynchronizationContext.Current;
        _captureController = captureController ?? new PassiveCanMonitorController();
        _captureSnapshot = _captureController.GetSnapshot();
        _captureController.SnapshotChanged += OnCaptureSnapshotChanged;
        UpdateCaptureDisplayText(_captureSnapshot);
    }

    /// <summary>Raised on the calling context of <see cref="LoadAsync"/> after a current load is applied.</summary>
    public event EventHandler? Changed;

    /// <summary>Physical live acquisition is not available from this view.</summary>
    public static bool PhysicalModeLocked => true;

    public PassiveCanMonitorController CaptureController => _captureController;
    public PassiveCanMonitorSnapshot CaptureSnapshot => _captureSnapshot;
    public PassiveCanCaptureState CaptureState => _captureSnapshot.State;
    public long CaptureGenerationId => _captureSnapshot.GenerationId;
    public long ConfirmedCommitCursor => _captureSnapshot.ConfirmedCommitCursor;
    public int ProvisionalFrameCount => _captureSnapshot.ProvisionalFrameCount;
    public string CaptureStateText { get; private set; } = string.Empty;
    public string CommitCursorText { get; private set; } = string.Empty;

    public string Status { get; private set; } = "No raw CAN session loaded.";
    public string SummaryText { get; private set; } = string.Empty;
    public string? LoadedSessionId => _projection?.Summary.SessionId;

    /// <summary>Workspace and session of the data on screen, or null when nothing is loaded. The same ID in two workspaces is two sessions.</summary>
    public (string Workspace, string SessionId)? LoadedSessionKey => _loadedKey;

    /// <summary>Read-only detail of the selected row, or null.</summary>
    public CanFrameDetail? Detail { get; private set; }

    /// <summary>Read-only decoded synthetic sequence observation for the selected row, or null when not applicable.</summary>
    public string? DetailSequence { get; private set; }
    public int PageOffset { get; private set; }
    public IReadOnlyList<CanFrameKeyDisplayRow> Keys { get; private set; } = [];
    public IReadOnlyList<CanFrameDisplayRow> Page { get; private set; } = [];
    public bool CanGoPrevious => PageOffset > 0 || _projection is { FirstRow: > 0 };
    public bool CanGoNext => _projection is not null && (PageOffset + PageSize < _projection.Rows.Count || HasLaterPart);

    /// <summary>Position of the first shown row among all frame rows of the session, counting from 1.</summary>
    public long FirstShownRow => (_projection?.FirstRow ?? 0) + PageOffset + 1;

    /// <summary>All frame rows of the session, including those of parts not currently read.</summary>
    public long TotalRows => _projection is null ? 0 : _projection.Rows.Count + _projection.Summary.RowsNotRetained;

    private bool HasLaterPart => _projection is { Rows.Count: > 0 } p && p.FirstRow + p.Rows.Count < TotalRows;


    /// <summary>Loads a committed session. Returns false when the result was discarded, failed or cancelled.</summary>
    public Task<bool> LoadAsync(string workspaceRoot, string sessionId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        return RunAsync(
            $"Reading raw CAN frames of '{sessionId}'...",
            async ct => (workspaceRoot, sessionId, await _opener(workspaceRoot, sessionId, ct).ConfigureAwait(false)),
            cancellationToken);
    }

    /// <summary>
    /// Records the synthetic CAN demo and shows it. Both steps run on a worker thread, so a blocking SQLite call never
    /// blocks the caller; the result is applied on the caller's context unless a newer request superseded it.
    /// </summary>
    public Task<bool> RecordDemoAndLoadAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        return RunAsync(
            "Recording the synthetic raw CAN demo...",
            async ct =>
            {
                string sessionId = await _recorder(workspaceRoot, ct).ConfigureAwait(false);
                return (workspaceRoot, sessionId, await _opener(workspaceRoot, sessionId, ct).ConfigureAwait(false));
            },
            cancellationToken);
    }

    /// <summary>
    /// Runs one bounded synthetic passive CAN capture over an injected fake duplex stream,
    /// coalescing provisional updates with generation IDs, keeping confirmed SQLite commit cursors
    /// visibly separate, and reopening the exact <c>(workspaceRoot, sessionId)</c> on completion.
    /// Physical ports are never opened.
    /// </summary>
    public async Task<bool> StartSyntheticCaptureAndReopenAsync(
        string workspaceRoot,
        string sessionId,
        Func<(Stream Transport, Action CloseTransport)> duplexStreamFactory,
        int bitrateBps = 500_000,
        byte busId = 1,
        TimeSpan? cleanupDeadline = null,
        TimeSpan? hardShutdownDeadline = null,
        RecordingOptions? recordingOptions = null,
        CancellationToken reopenCancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(duplexStreamFactory);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeKey = (workspaceRoot, sessionId);
            _pending?.Cancel();
            _pending = null;
            _generation++;
            ClearLoaded($"Starting synthetic passive CAN capture '{sessionId}'...");
        }

        Changed?.Invoke(this, EventArgs.Empty);

        PassiveCanCaptureResult? result = await _captureController.StartSyntheticCaptureAsync(
            workspaceRoot,
            sessionId,
            duplexStreamFactory,
            bitrateBps,
            busId,
            cleanupDeadline,
            hardShutdownDeadline,
            recordingOptions).ConfigureAwait(true);

        if (result is null)
        {
            return false;
        }

        PassiveCanMonitorSnapshot latest = _captureController.GetSnapshot();
        if (!SameKey(latest.WorkspaceRoot is null || latest.SessionId is null ? null : (latest.WorkspaceRoot, latest.SessionId), (workspaceRoot, sessionId)))
        {
            return false;
        }

        if (result.Recording.CommittedObservationCount <= 0 && result.TerminalState == PassiveCanCaptureState.Faulted)
        {
            return false;
        }

        return await RunAsync(
            $"Reopening persisted CAN session '{sessionId}'...",
            async ct => (workspaceRoot, sessionId, await _opener(workspaceRoot, sessionId, ct).ConfigureAwait(false)),
            reopenCancellationToken).ConfigureAwait(true);
    }

    public bool RequestStopCapture(TimeSpan? hardDeadline = null) => _captureController.RequestStop(hardDeadline);

    /// <summary>
    /// Follows the active session of the window. A different workspace or session clears the view at once and cancels
    /// pending work; the new session is read only while the view is visible. Announcing the same active session again
    /// keeps what is shown, and loads it only when nothing is loaded or loading and the view is visible.
    /// Returns true when a load was applied.
    /// </summary>
    public async Task<bool> SetActiveSessionAsync(string? workspaceRoot, string? sessionId, bool visible)
    {
        (string, string)? key = string.IsNullOrWhiteSpace(workspaceRoot) || string.IsNullOrWhiteSpace(sessionId)
            ? null
            : (workspaceRoot, sessionId);
        bool idle, switched = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!SameKey(_activeKey, key))
            {
                _activeKey = key;
                _generation++;
                _pending?.Cancel();
                _pending = null;
                ClearLoaded(key is null ? "No raw CAN session loaded." : $"Session '{key.Value.Item2}' selected. Raw CAN frames load when this view is shown.");
                switched = true;
            }

            idle = _projection is null && _pending is null;
        }

        if (switched)
        {
            await _captureController.SelectSessionAsync(workspaceRoot, sessionId).ConfigureAwait(true);
            Changed?.Invoke(this, EventArgs.Empty);
        }

        if (!visible || key is null || !idle)
        {
            return false;
        }

        return await LoadAsync(key.Value.Item1, key.Value.Item2).ConfigureAwait(true);
    }

    private async Task<bool> RunAsync(
        string progress,
        Func<CancellationToken, Task<(string Workspace, string SessionId, CanFrameProjection Projection)>> work,
        CancellationToken cancellationToken)
    {
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        long generation;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _pending?.Cancel();
            _pending = cts;
            generation = ++_generation;
        }

        Status = progress;
        try
        {
            // Microsoft.Data.Sqlite is synchronous: the whole read runs on a pool thread, never on the calling UI thread.
            (string workspace, string session, CanFrameProjection projection) = await Task
                .Run(() => work(cts.Token), CancellationToken.None)
                .ConfigureAwait(true);
            lock (_gate)
            {
                if (_disposed || generation != _generation)
                {
                    return false;
                }
            }

            Apply(projection, workspace, session);
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or System.Data.Common.DbException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException)
        {
            lock (_gate)
            {
                if (_disposed || generation != _generation)
                {
                    return false;
                }
            }

            Status = $"Raw CAN frames could not be read: {ex.Message}. Previously loaded data, if any, is unchanged.";
            Changed?.Invoke(this, EventArgs.Empty);
            return false;
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_pending, cts))
                {
                    _pending = null;
                }
            }

            cts.Dispose();
        }
    }

    private static bool SameKey((string Workspace, string SessionId)? a, (string Workspace, string SessionId)? b) =>
        a is null || b is null
            ? a is null && b is null
            : string.Equals(a.Value.Workspace, b.Value.Workspace, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Value.SessionId, b.Value.SessionId, StringComparison.Ordinal);

    private void ClearLoaded(string status)
    {
        _projection = null;
        _loadedKey = null;
        _keysByKey = [];
        PageOffset = 0;
        Keys = [];
        Page = [];
        Detail = null;
        DetailSequence = null;
        SummaryText = string.Empty;
        Status = status;
        ClearMonitor();
    }

    /// <summary>The next page, reading the next part of a long recording when this part is used up.</summary>
    public async Task<bool> NextPageAsync()
    {
        if (_projection is null)
        {
            return false;
        }

        if (PageOffset + PageSize < _projection.Rows.Count)
        {
            return NextPage();
        }

        return HasLaterPart
            && await LoadPartAsync(new CanFrameProjectionOptions { FirstRetainedRow = _projection.FirstRow + _projection.Rows.Count }).ConfigureAwait(true);
    }

    /// <summary>The previous page, reading the earlier part of a long recording when at the start of this part.</summary>
    public async Task<bool> PreviousPageAsync()
    {
        if (_projection is null)
        {
            return false;
        }

        if (PageOffset > 0)
        {
            return PreviousPage();
        }

        if (_projection.FirstRow == 0
            || !await LoadPartAsync(new CanFrameProjectionOptions { FirstRetainedRow = Math.Max(0, _projection.FirstRow - _blockSize) }).ConfigureAwait(true))
        {
            return false;
        }

        MoveTo((_projection!.Rows.Count - 1) / PageSize * PageSize, forceRaise: true);
        return true;
    }

    /// <summary>Like <see cref="TryGoToAppendIndex"/>, but also reads the part of a long recording that holds the record.</summary>
    public async Task<string> GoToAsync(string? text)
    {
        if (TryGoToAppendIndex(text, out string message))
        {
            return message;
        }

        if (_projection is not { Summary.RowsNotRetained: > 0 }
            || !long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long appendIndex)
            || !await LoadPartAsync(new CanFrameProjectionOptions { SeekAppendIndex = appendIndex }).ConfigureAwait(true))
        {
            return message;
        }

        TryGoToAppendIndex(text, out message);
        return message;
    }

    private Task<bool> LoadPartAsync(CanFrameProjectionOptions part)
    {
        if (_loadedKey is not { } key)
        {
            return Task.FromResult(false);
        }

        return RunAsync(
            $"Reading another part of '{key.SessionId}'...",
            async ct => (key.Workspace, key.SessionId, await _partOpener(key.Workspace, key.SessionId, part with { MaxRetainedRows = _blockSize }, ct).ConfigureAwait(false)),
            CancellationToken.None);
    }

    public bool NextPage() => MoveTo(PageOffset + PageSize);

    public bool PreviousPage() => MoveTo(Math.Max(0, PageOffset - PageSize));

    /// <summary>Shows the page containing the retained row with this original append index. Returns false when it is not retained.</summary>
    public bool GoToAppendIndex(long appendIndex)
    {
        if (_projection is null)
        {
            return false;
        }

        int index = _projection.IndexOfAppendIndex(appendIndex);
        if (index < 0)
        {
            return false;
        }

        return MoveTo(index / PageSize * PageSize, forceRaise: true);
    }

    /// <summary>Cancels the pending load, if any, and invalidates its result. The loaded projection stays visible.</summary>
    public void CancelPending()
    {
        lock (_gate)
        {
            _generation++;
            _pending?.Cancel();
        }
    }

    /// <summary>Cancels pending work for good. The model cannot load afterwards.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _generation++;
            _pending?.Cancel();
        }

        _captureController.SnapshotChanged -= OnCaptureSnapshotChanged;
        _ = _captureController.DisposeAsync().AsTask();
    }

    private void OnCaptureSnapshotChanged(PassiveCanMonitorSnapshot snapshot)
    {
        if (_callerSyncContext is not null && SynchronizationContext.Current != _callerSyncContext)
        {
            _callerSyncContext.Post(static state =>
            {
                var (vm, snap) = ((CanFrameViewModel, PassiveCanMonitorSnapshot))state!;
                vm.ApplyCaptureSnapshot(snap);
            }, (this, snapshot));
            return;
        }

        ApplyCaptureSnapshot(snapshot);
    }

    private void ApplyCaptureSnapshot(PassiveCanMonitorSnapshot snapshot)
    {
        lock (_gate)
        {
            if (_disposed || snapshot.GenerationId != _captureController.GenerationId)
            {
                return;
            }
        }

        _captureSnapshot = snapshot;
        UpdateCaptureDisplayText(snapshot);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateCaptureDisplayText(PassiveCanMonitorSnapshot snapshot)
    {
        string tailTag = snapshot.HasUnknownTail ? " | unknown tail" : string.Empty;
        string lossTag = snapshot.HasUnknownLoss ? " | unknown loss" : string.Empty;
        string recorderTag = snapshot.IsSessionLockHeld ? " | recording still being closed" : string.Empty;
        CaptureStateText = string.Create(
            CultureInfo.InvariantCulture,
            $"Monitor: {snapshot.State} (gen {snapshot.GenerationId}) | Physical locked: {snapshot.PhysicalModeLocked}{tailTag}{lossTag}{recorderTag}");
        CommitCursorText = string.Create(
            CultureInfo.InvariantCulture,
            $"Provisional frames: {snapshot.ProvisionalFrameCount} | Confirmed SQLite cursor: {snapshot.ConfirmedCommitCursor} ({snapshot.ConfirmedObservationCount} obs)");
    }

    private bool MoveTo(int offset, bool forceRaise = false)
    {
        if (_projection is null || offset < 0 || offset >= Math.Max(1, _projection.Rows.Count))
        {
            return false;
        }

        if (offset == PageOffset && !forceRaise)
        {
            return false;
        }

        PageOffset = offset;
        BuildPage();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Shows the detail of the retained row with this original append index. Returns false when there is no such row.</summary>
    public bool SelectAppendIndex(long appendIndex)
    {
        if (_projection is null || !_projection.TryGetRowByAppendIndex(appendIndex, out CanFrameRow? row) || row is null)
        {
            return false;
        }

        Detail = ToDetail(row);
        DetailSequence = FormatDetailSequence(_projection, appendIndex);
        SelectFrame(row.Envelope);
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>
    /// Parses an append index typed by the user, shows the page that holds it and selects its detail.
    /// On failure <paramref name="message"/> says why and the view is unchanged.
    /// </summary>
    public bool TryGoToAppendIndex(string? text, out string message)
    {
        if (_projection is null)
        {
            message = "No raw CAN session is loaded.";
            return false;
        }

        if (!long.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out long appendIndex))
        {
            message = "Enter the append index as a whole number.";
            return false;
        }

        if (_projection.Summary.EvidenceRecordAppendIndices.Contains(appendIndex))
        {
            message = $"Append index {appendIndex} is an evidence record, not a raw CAN frame.";
            return false;
        }

        if (!GoToAppendIndex(appendIndex) || !SelectAppendIndex(appendIndex))
        {
            message = $"Append index {appendIndex} is not a retained frame row of this session.";
            return false;
        }

        message = $"Showing append index {appendIndex}.";
        return true;
    }

    private void Apply(CanFrameProjection projection, string workspace, string sessionId)
    {
        _projection = projection;
        _loadedKey = (workspace, sessionId);
        Detail = null;
        DetailSequence = null;
        _keysByKey = projection.Summary.Keys.ToDictionary(static k => k.Key);
        PageOffset = 0;
        Keys = [.. projection.Summary.Keys.Select(ToKeyRow)];
        CanFrameProjectionSummary s = projection.Summary;
        string sequenceSummary = s.SequenceSummary is { DecodedCount: > 0 } seq
            ? string.Create(CultureInfo.InvariantCulture, $" | {seq.DecodedCount} seq ({seq.DiscontinuityCount} discontinuities)")
            : string.Empty;
        SummaryText = string.Create(
            CultureInfo.InvariantCulture,
            $"{s.RecordCount} records | {s.ValidFrameCount} valid frames | {s.InvalidEnvelopeCount} invalid envelopes | {s.UnsupportedFormatCount} unsupported | {s.ErrorFrameCount} error frames | {s.EvidenceRecordCount} evidence records skipped | {s.GapRecordCount} gaps | {s.Keys.Length} keys | {s.RowsNotRetained} rows not retained | {s.KeyOverflowFrameCount} frames of keys beyond the key cap | origin {s.Origin}, {s.Verification}{sequenceSummary}");
        Status = $"Raw CAN replay of '{s.SessionId}' (read-only; physical mode locked).";
        BuildPage();
        LoadMonitor(projection);
    }

    private void BuildPage()
    {
        CanFrameProjection projection = _projection!;
        CanFramePage page = projection.Page(PageOffset, PageSize);
        Page = [.. page.Rows.Select(ToDisplayRow)];
    }

    private CanFrameDisplayRow ToDisplayRow(CanFrameRow row)
    {
        string segment = row.SegmentId.ToString(CultureInfo.InvariantCulture);
        string ticks = row.Ticks.ToString(CultureInfo.InvariantCulture);
        if (row.Envelope is not { } env || row.Key is not { } key)
        {
            string label = row.Validity == CanFrameValidity.UnsupportedFormat ? "Unsupported format" : "Invalid envelope";
            return new CanFrameDisplayRow(row.AppendIndex, segment, ticks, "-", "-", "-", "-", string.Empty, "-", "-", $"{label}: {row.InvalidReason}");
        }

        _keysByKey.TryGetValue(key, out CanFrameKeySummary? summary);
        string sequence = FormatRowSequence(_projection, row.AppendIndex);
        return new CanFrameDisplayRow(
            row.AppendIndex,
            segment,
            ticks,
            env.BusId.ToString(CultureInfo.InvariantCulture),
            key.IdText,
            Flags(key),
            env.Dlc.ToString(CultureInfo.InvariantCulture),
            HexBytes(env.Data.AsSpan()),
            summary is null ? "-" : summary.FrameCount.ToString(CultureInfo.InvariantCulture),
            summary is null ? "-" : summary.Rate.ToString(),
            env.IsErrorFrame ? "Valid (error frame)" : "Valid",
            sequence);
    }

    private static string FormatRowSequence(CanFrameProjection? projection, long appendIndex)
    {
        if (projection is null || !projection.TryGetSequenceObservationByAppendIndex(appendIndex, out CanSequenceObservation? obs) || obs is null)
        {
            return "-";
        }

        return obs.HasDiscontinuity
            ? string.Create(CultureInfo.InvariantCulture, $"{obs.Value} {obs.Units} (discontinuity; {obs.DefinitionId})")
            : string.Create(CultureInfo.InvariantCulture, $"{obs.Value} {obs.Units} ({obs.DefinitionId})");
    }

    private static string? FormatDetailSequence(CanFrameProjection? projection, long appendIndex)
    {
        if (projection is null || !projection.TryGetSequenceObservationByAppendIndex(appendIndex, out CanSequenceObservation? obs) || obs is null)
        {
            return null;
        }

        string baseText = string.Create(
            CultureInfo.InvariantCulture,
            $"{obs.Value} {obs.Units} (mod {obs.Modulus}) | {obs.DefinitionId} v{obs.DefinitionVersion} | source append {obs.AppendIndex}");
        return obs.HasDiscontinuity && obs.ObservationNote is { Length: > 0 } note
            ? $"{baseText} | {note}"
            : baseText;
    }

    private static CanFrameDetail ToDetail(CanFrameRow row)
    {
        ImmutableArray<byte> head = row.RawPayloadHead.IsDefault ? ImmutableArray<byte>.Empty : row.RawPayloadHead;
        string hex = HexBytes(head.AsSpan());
        if (row.PayloadLength > head.Length)
        {
            hex += string.Create(CultureInfo.InvariantCulture, $" ... (first {head.Length} of {row.PayloadLength} bytes)");
        }

        string validity = row.Validity switch
        {
            CanFrameValidity.Valid => row.Envelope is { IsErrorFrame: true } ? "Valid (error frame)" : "Valid",
            CanFrameValidity.UnsupportedFormat => $"Unsupported format: {row.InvalidReason}",
            _ => $"Invalid envelope: {row.InvalidReason}",
        };
        return new CanFrameDetail(
            row.SessionId,
            row.SegmentId.ToString(CultureInfo.InvariantCulture),
            row.AppendIndex,
            row.Ticks.ToString(CultureInfo.InvariantCulture),
            row.SourceSequence?.ToString(CultureInfo.InvariantCulture) ?? "-",
            row.PayloadFormatId,
            hex,
            validity);
    }

    private static CanFrameKeyDisplayRow ToKeyRow(CanFrameKeySummary s) => new(
        s.Key.SegmentId.ToString(CultureInfo.InvariantCulture),
        s.Key.BusId.ToString(CultureInfo.InvariantCulture),
        s.Key.IdText,
        Flags(s.Key),
        s.FrameCount.ToString(CultureInfo.InvariantCulture),
        s.Rate.ToString(),
        HexBytes(s.LastData.Span),
        s.FirstAppendIndex,
        s.LastAppendIndex);

    private static string HexBytes(ReadOnlySpan<byte> bytes)
    {
        var parts = new string[bytes.Length];
        for (int i = 0; i < bytes.Length; i++)
        {
            parts[i] = bytes[i].ToString("X2", CultureInfo.InvariantCulture);
        }

        return string.Join(' ', parts);
    }

    private static string Flags(CanFrameKey key) =>
        (key.IsExtended ? "EXT" : "STD") + key.FrameType switch
        {
            CanFrameType.RemoteRequest => " RTR",
            CanFrameType.Error => " ERR",
            _ => string.Empty,
        };
}
