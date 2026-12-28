namespace OpenVehicleLab.Desktop.Sessions;

/// <summary>
/// Coordinates asynchronous read-only session switching with monotonic request generations,
/// automatic cancellation of superseded opens, and an atomic publication contract:
/// if opening a target session fails, is cancelled, or is superseded, the previously committed
/// <see cref="ActiveSession"/> and <see cref="ActiveReference"/> remain completely untouched.
/// </summary>
public sealed class SessionSwitchCoordinator : IDisposable
{
    private readonly Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> _defaultOpener;
    private readonly object _gate = new();

    private long _latestGeneration;
    private CancellationTokenSource? _inFlightCts;
    private LoadedDiagnosticSession? _activeSession;
    private SessionReference? _activeReference;
    private bool _disposed;

    public SessionSwitchCoordinator(
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>>? openSessionAsync = null)
    {
        _defaultOpener = openSessionAsync ?? DefaultOpenSessionAsync;
    }

    public event EventHandler<SessionReference?>? ActiveSessionChanged;

    public LoadedDiagnosticSession? ActiveSession
    {
        get
        {
            lock (_gate)
            {
                return _activeSession;
            }
        }
    }

    public SessionReference? ActiveReference
    {
        get
        {
            lock (_gate)
            {
                return _activeReference;
            }
        }
    }

    public long LatestGeneration
    {
        get
        {
            lock (_gate)
            {
                return _latestGeneration;
            }
        }
    }

    public Task<(bool Committed, bool SupersededOrCanceled, LoadedDiagnosticSession? ActiveSession, SessionReference? ActiveReference, Exception? Error)> SwitchAsync(
        SessionReference target,
        CancellationToken cancellationToken = default) =>
        SwitchAsync(target, _defaultOpener, cancellationToken);

    public async Task<(bool Committed, bool SupersededOrCanceled, LoadedDiagnosticSession? ActiveSession, SessionReference? ActiveReference, Exception? Error)> SwitchAsync(
        SessionReference target,
        Func<SessionReference, CancellationToken, Task<LoadedDiagnosticSession>> openSessionAsync,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(openSessionAsync);
        if (target.IsLegacyAmbiguous || string.IsNullOrWhiteSpace(target.WorkspaceRoot))
        {
            throw new ArgumentException(
                $"Cannot open ambiguous or workspace-less session reference '{target.SessionId}'. Resolve to an exact workspace first.",
                nameof(target));
        }

        CancellationTokenSource requestCts;
        CancellationTokenSource? previousCts;
        long requestGeneration;

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            requestGeneration = ++_latestGeneration;
            previousCts = _inFlightCts;
            requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _inFlightCts = requestCts;
        }

        if (previousCts is not null)
        {
            try
            {
                await previousCts.CancelAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // Previous request already finished and disposed its CTS.
            }
        }

        SessionReference? committedForEvent = null;
        try
        {
            LoadedDiagnosticSession loaded = await openSessionAsync(target, requestCts.Token).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(loaded);

            string loadedWorkspace = SessionReference.NormalizeWorkspaceRoot(loaded.WorkspaceRoot);
            if (!string.Equals(loadedWorkspace, target.WorkspaceRoot, SessionReference.PathComparison)
                || !string.Equals(loaded.SessionId, target.SessionId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Session opener returned '{loaded.SessionId}' @ '{loadedWorkspace}' instead of requested '{target.SessionId}' @ '{target.WorkspaceRoot}'.");
            }

            lock (_gate)
            {
                if (_disposed || requestGeneration != _latestGeneration || requestCts.IsCancellationRequested)
                {
                    return (false, true, _activeSession, _activeReference, null);
                }

                SessionReference committedRef = target with
                {
                    EvidenceDigest = loaded.Report.EvidenceDigest ?? target.EvidenceDigest,
                };
                _activeSession = loaded;
                _activeReference = committedRef;
                committedForEvent = committedRef;

                return (true, false, _activeSession, _activeReference, null);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                return (false, true, _activeSession, _activeReference, null);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lock (_gate)
            {
                bool stale = _disposed || requestGeneration != _latestGeneration || requestCts.IsCancellationRequested;
                return stale
                    ? (false, true, _activeSession, _activeReference, null)
                    : (false, false, _activeSession, _activeReference, ex);
            }
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_inFlightCts, requestCts))
                {
                    _inFlightCts = null;
                }
            }

            requestCts.Dispose();

            if (committedForEvent is not null)
            {
                ActiveSessionChanged?.Invoke(this, committedForEvent);
            }
        }
    }

    public void ClearActiveSession()
    {
        CancellationTokenSource? ctsToCancel;
        bool hadActive;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ++_latestGeneration;
            ctsToCancel = _inFlightCts;
            _inFlightCts = null;
            hadActive = _activeSession is not null || _activeReference is not null;
            _activeSession = null;
            _activeReference = null;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Request finished concurrently.
            }
        }

        if (hadActive)
        {
            ActiveSessionChanged?.Invoke(this, null);
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? ctsToCancel;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            ++_latestGeneration;
            ctsToCancel = _inFlightCts;
            _inFlightCts = null;
        }

        if (ctsToCancel is not null)
        {
            try
            {
                ctsToCancel.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Request finished concurrently.
            }
        }
    }

    private static Task<LoadedDiagnosticSession> DefaultOpenSessionAsync(
        SessionReference reference,
        CancellationToken cancellationToken) =>
        DesktopSessionService.OpenSessionReadOnlyAsync(
            reference.WorkspaceRoot!,
            reference.SessionId,
            vehicleProfile: null,
            manualDtcs: null,
            cancellationToken: cancellationToken);
}
