using System.Collections.Immutable;
using System.IO;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Lifecycle;

/// <summary>
/// Concrete <see cref="IAcquisitionSessionRunner"/> bridging single-owner <see cref="ElmAcquisitionSession"/>
/// and <see cref="RecordingCoordinator.RecordAsync"/> over the simulator or a permitted car-reader link and SQLite storage.
/// </summary>
public sealed class ElmAcquisitionSessionRunner : IAcquisitionSessionRunner
{
    private readonly ElmAcquisitionSession _session;
    private readonly Func<CancellationToken, Task<IElmTextTransport>> _transportFactory;
    private readonly Func<string, ISessionStore> _sessionStoreFactory;
    private volatile ElmObservationSource? _source;
    private bool _disposed;

    public ElmAcquisitionSessionRunner(
        Func<IElmTextTransport>? transportFactory = null,
        Func<string, ISessionStore>? sessionStoreFactory = null,
        TimeSpan? commandTimeout = null,
        ElmConnectionProfile? profile = null,
        Func<CancellationToken, Task<IElmTextTransport>>? asyncTransportFactory = null)
    {
        if (profile is { IsCarReader: true } && transportFactory is null && asyncTransportFactory is null)
        {
            throw new ArgumentNullException(nameof(transportFactory), "A car connection must never fall back to the simulator.");
        }

        _session = new ElmAcquisitionSession(profile ?? ElmConnectionProfile.CreateSimulator(commandTimeout));
        Func<IElmTextTransport> direct = transportFactory ?? (static () => SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9));
        _transportFactory = asyncTransportFactory ?? (_ => Task.FromResult(direct()));
        _sessionStoreFactory = sessionStoreFactory ?? (static workspace => new SqliteSessionStore(workspace));
    }

    public ElmAcquisitionState AdapterState => _session.State;

    public bool IsConnected => _session.State is ElmAcquisitionState.Ready or ElmAcquisitionState.Recording or ElmAcquisitionState.Stopping;

    public string AdapterIdentity => _session.AdapterIdentity;

    public string ProtocolDescription => _session.ProtocolDescription;

    public ImmutableHashSet<byte> DiscoveredSupportedPids => _session.DiscoveredSupportedPids;

    public ImmutableArray<ElmAcquisitionObservation> DiscoveryObservations => _session.DiscoveryObservations;

    public string? LastError => _session.LastError;

    public int? OneTimeReadsLeft => _source?.OneTimeReadsLeft;

    public (double Volts, int Number)? BatteryReading => _session.BatteryReading;

    public IReadOnlyList<string> LinkNotes => _session.LinkNotes;

    public bool MarkEvent(EventBookmarkKind kind, string? note) => _source?.MarkEvent(kind, note) ?? false;

    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        IElmTextTransport transport = await _transportFactory(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Transport factory returned null.");

        try
        {
            await _session.ConnectAsync(transport, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        await _session.DisconnectAsync().ConfigureAwait(false);
    }

    public async Task<RecordingResult> RunRecordingAsync(
        IReadOnlyList<ElmApprovedOperation> polledOperations,
        string workspaceRoot,
        string sessionId,
        TimeSpan pollInterval,
        int maxCycles,
        RecordingOptions recordingOptions,
        Action<AcquisitionLifecycleState> onPhaseChanged,
        Action<ElmAcquisitionObservation> onObservation,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(polledOperations);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(recordingOptions);
        ArgumentNullException.ThrowIfNull(onPhaseChanged);
        ArgumentNullException.ThrowIfNull(onObservation);

        cancellationToken.ThrowIfCancellationRequested();
        onPhaseChanged(AcquisitionLifecycleState.Starting);

        Directory.CreateDirectory(workspaceRoot);
        ISessionStore store = _sessionStoreFactory(workspaceRoot)
            ?? throw new InvalidOperationException("Session store factory returned null.");

        ElmObservationSource source = _session.CreateRecordingSource(
            polledOperations,
            pollInterval,
            maxCycles,
            onObservation,
            cancellationToken);
        _source = source;

        try
        {
            onPhaseChanged(AcquisitionLifecycleState.Recording);
            return await RecordingCoordinator
                .RecordAsync(source, store, recordingOptions, sessionId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await source.DisposeAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _session.DisposeAsync().ConfigureAwait(false);
    }
}
