using System.Collections.Immutable;
using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.Acquisition;

/// <summary>
/// Authoritative, UI-independent state tracker for acquisition truthfulness (OVL-D1).
/// Enforces strict separation between source kind, adapter lifecycle, live UI preview counts,
/// session-level SQLite finalization/persistence, and on-disk navigation eligibility.
/// </summary>
public sealed class AcquisitionTruthfulnessTracker
{
    private readonly object _gate = new();
    private readonly Func<string, bool> _fileExists;
    private readonly AcquisitionSourceKind _sourceKind;

    private ElmAcquisitionState _lifecycleState = ElmAcquisitionState.Disconnected;
    private AcquisitionPersistenceState _persistenceState = AcquisitionPersistenceState.NotStarted;
    private bool _isTerminal;
    private string? _workspaceRoot;
    private string? _sessionId;
    private string? _adapterIdentity;
    private string? _protocolDescription;
    private int _discoveredPidCount;
    private string? _connectionError;

    private bool? _finalizationConfirmed;
    private CompletenessStatus? _completeness;
    private RuntimeSessionState? _finalRuntimeState;
    private OperationalOutcome? _operationalOutcome;
    private ImmutableArray<string> _completenessReasons = [];
    private int _livePreviewCount;
    private int? _committedObservationCount;
    private long? _knownLostCount;
    private bool? _hasUnknownLoss;
    private RecordingProgressConfidence? _progressConfidence;
    private bool _hasAmbiguousCommit;
    private string? _failureDetail;

    private AcquisitionStatusSnapshot _current;

    /// <summary>
    /// Initializes a new <see cref="AcquisitionTruthfulnessTracker"/>.
    /// </summary>
    /// <param name="sourceKind">Evidence origin / hardware lock posture for this monitor surface.</param>
    /// <param name="fileExists">Optional file-existence predicate (defaults to <see cref="File.Exists(string?)"/>).</param>
    public AcquisitionTruthfulnessTracker(
        AcquisitionSourceKind sourceKind = AcquisitionSourceKind.SyntheticSimulator,
        Func<string, bool>? fileExists = null)
    {
        _sourceKind = sourceKind;
        _fileExists = fileExists ?? File.Exists;
        _current = BuildSnapshotLocked();
    }

    /// <summary>Gets the latest immutable truthfulness snapshot.</summary>
    public AcquisitionStatusSnapshot Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>
    /// Updates adapter connection/lifecycle metadata without discarding an already-completed
    /// terminal session's finalization or persistence banners.
    /// </summary>
    public AcquisitionStatusSnapshot SetConnectionState(
        ElmAcquisitionState state,
        string? adapterIdentity = null,
        string? protocolDescription = null,
        int discoveredPidCount = 0,
        string? errorDetail = null)
    {
        lock (_gate)
        {
            _lifecycleState = state;
            if (state == ElmAcquisitionState.Ready)
            {
                _adapterIdentity = adapterIdentity;
                _protocolDescription = protocolDescription;
                _discoveredPidCount = Math.Max(0, discoveredPidCount);
                _connectionError = null;
            }
            else if (state == ElmAcquisitionState.Disconnected)
            {
                _adapterIdentity = null;
                _protocolDescription = null;
                _discoveredPidCount = 0;
                _connectionError = null;
            }
            else if (state == ElmAcquisitionState.Faulted)
            {
                _connectionError = errorDetail;
            }
            else if (state == ElmAcquisitionState.Connecting)
            {
                _connectionError = null;
            }

            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    /// <summary>
    /// Transitions the tracker into an active, unconfirmed live-recording run and clears any prior run's
    /// finalization state and navigation eligibility.
    /// </summary>
    public AcquisitionStatusSnapshot BeginRecording(string workspaceRoot, string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        lock (_gate)
        {
            _workspaceRoot = workspaceRoot;
            _sessionId = sessionId;
            _lifecycleState = ElmAcquisitionState.Recording;
            _persistenceState = AcquisitionPersistenceState.PreviewOnlyPending;
            _isTerminal = false;
            _finalizationConfirmed = null;
            _completeness = null;
            _finalRuntimeState = null;
            _operationalOutcome = null;
            _completenessReasons = [];
            _livePreviewCount = 0;
            _committedObservationCount = null;
            _knownLostCount = null;
            _hasUnknownLoss = null;
            _progressConfidence = null;
            _hasAmbiguousCommit = false;
            _failureDetail = null;

            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    /// <summary>
    /// Records that a live UI observation preview arrived via callback.
    /// Does not assert SQLite durability and never reverts a terminal session back to pending.
    /// </summary>
    public AcquisitionStatusSnapshot RecordLivePreview()
    {
        lock (_gate)
        {
            if (!_isTerminal)
            {
                _livePreviewCount++;
            }

            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    /// <summary>
    /// Marks the active recording as stopping/draining while SQLite finalization remains pending.
    /// </summary>
    public AcquisitionStatusSnapshot MarkStopping()
    {
        lock (_gate)
        {
            _lifecycleState = ElmAcquisitionState.Stopping;
            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    /// <summary>
    /// Finalizes the current acquisition run from an optional <see cref="RecordingResult"/> and/or error,
    /// checking actual on-disk SQLite presence before allowing evidence navigation.
    /// </summary>
    public AcquisitionStatusSnapshot CompleteRecording(
        RecordingResult? result,
        string? errorDetail,
        ElmAcquisitionState currentAdapterState)
    {
        lock (_gate)
        {
            _isTerminal = true;
            _lifecycleState = currentAdapterState;

            if (result is not null)
            {
                if (!string.IsNullOrWhiteSpace(result.SessionId))
                {
                    _sessionId = result.SessionId;
                }

                _finalizationConfirmed = result.FinalizationConfirmed;
                _completeness = result.Completeness;
                _finalRuntimeState = result.FinalRuntimeState;
                _operationalOutcome = result.OperationalOutcome;
                _completenessReasons = result.CompletenessReasons.IsDefault
                    ? []
                    : result.CompletenessReasons;
                _committedObservationCount = result.CommittedObservationCount;
                _knownLostCount = result.KnownLostCount;
                _hasUnknownLoss = result.HasUnknownLoss;
                _progressConfidence = result.ProgressConfidence;
                _hasAmbiguousCommit = result.HasAmbiguousCommit;
                _failureDetail = !string.IsNullOrWhiteSpace(errorDetail)
                    ? errorDetail
                    : result.FailureDetail;

                if (result.FinalizationConfirmed && result.Completeness == CompletenessStatus.Complete)
                {
                    _persistenceState = AcquisitionPersistenceState.SessionConfirmedComplete;
                }
                else if (result.FinalizationConfirmed)
                {
                    _persistenceState = AcquisitionPersistenceState.SessionConfirmedIncomplete;
                }
                else
                {
                    _persistenceState = AcquisitionPersistenceState.UnconfirmedOrFaulted;
                }
            }
            else
            {
                _finalizationConfirmed = false;
                _completeness = null;
                _finalRuntimeState = null;
                _operationalOutcome = null;
                _completenessReasons = [];
                _committedObservationCount = null;
                _knownLostCount = null;
                _hasUnknownLoss = null;
                _progressConfidence = null;
                _hasAmbiguousCommit = false;
                _failureDetail = string.IsNullOrWhiteSpace(errorDetail)
                    ? "Recording ended without a finalization result."
                    : errorDetail;
                _persistenceState = AcquisitionPersistenceState.UnconfirmedOrFaulted;
            }

            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    /// <summary>
    /// Re-evaluates the current snapshot (for example, to re-check on-disk SQLite file existence).
    /// </summary>
    public AcquisitionStatusSnapshot Refresh()
    {
        lock (_gate)
        {
            _current = BuildSnapshotLocked();
            return _current;
        }
    }

    private AcquisitionStatusSnapshot BuildSnapshotLocked()
    {
        AcquisitionNavigationEligibility navigation = EvaluateNavigationLocked();
        bool hasDiscrepancy = _committedObservationCount.HasValue
            && _livePreviewCount > _committedObservationCount.Value;

        string lifecycleText = $"State: {_lifecycleState}";
        string sourceText = BuildSourceBannerLocked();
        string finalizationText = BuildFinalizationBannerLocked();
        string persistenceText = BuildPersistenceBannerLocked(navigation, hasDiscrepancy);

        return new AcquisitionStatusSnapshot(
            SourceKind: _sourceKind,
            LifecycleState: _lifecycleState,
            PersistenceState: _persistenceState,
            IsTerminal: _isTerminal,
            WorkspaceRoot: _workspaceRoot,
            SessionId: _sessionId,
            FinalizationConfirmed: _finalizationConfirmed,
            Completeness: _completeness,
            FinalRuntimeState: _finalRuntimeState,
            OperationalOutcome: _operationalOutcome,
            CompletenessReasons: _completenessReasons,
            LivePreviewObservationCount: _livePreviewCount,
            CommittedObservationCount: _committedObservationCount,
            KnownLostCount: _knownLostCount,
            HasUnknownLoss: _hasUnknownLoss,
            ProgressConfidence: _progressConfidence,
            HasAmbiguousCommit: _hasAmbiguousCommit,
            HasPreviewVsCommitDiscrepancy: hasDiscrepancy,
            FailureDetail: _failureDetail,
            LifecycleBannerText: lifecycleText,
            FinalizationBannerText: finalizationText,
            PersistenceBannerText: persistenceText,
            SourceBannerText: sourceText,
            Navigation: navigation);
    }

    private string BuildSourceBannerLocked() =>
        _sourceKind switch
        {
            AcquisitionSourceKind.SyntheticSimulator when !string.IsNullOrWhiteSpace(_adapterIdentity) =>
                $"SIMULATOR ONLY (SyntheticDeclared) • {_adapterIdentity} (Protocol {_protocolDescription ?? "Unknown"}) • Discovered {_discoveredPidCount} parameter bit(s) • Physical serial ports remain disabled until G1–G5 approval.",
            AcquisitionSourceKind.SyntheticSimulator =>
                "SIMULATOR ONLY (SyntheticDeclared) • Physical serial ports remain disabled until G1–G5 approval.",
            AcquisitionSourceKind.LiveCar =>
                $"REAL CAR (unverified) • {_adapterIdentity ?? "Not connected"} • Approved read requests only.",
            AcquisitionSourceKind.BenchPretendCar =>
                $"DESK PRETEND CAR (invented values, not a vehicle) • {_adapterIdentity ?? "Not connected"}",
            AcquisitionSourceKind.FileImport =>
                "FILE IMPORT (Offline) • Imported evidence; not live vehicle acquisition.",
            AcquisitionSourceKind.OfflineReplay =>
                "OFFLINE REPLAY (Committed SQLite) • Read-only session replay.",
            AcquisitionSourceKind.FuturePhysicalLocked =>
                "PHYSICAL ADAPTER LOCKED • Physical serial ports remain disabled until G1–G5 approval.",
            _ => "UNKNOWN SOURCE",
        };

    private string BuildFinalizationBannerLocked()
    {
        switch (_persistenceState)
        {
            case AcquisitionPersistenceState.NotStarted:
                return _lifecycleState == ElmAcquisitionState.Faulted && !string.IsNullOrWhiteSpace(_connectionError)
                    ? $"Finalization: Not started · Connection faulted: {_connectionError}"
                    : "Finalization: Not started (no recording run in this monitor yet).";

            case AcquisitionPersistenceState.PreviewOnlyPending:
                return _lifecycleState == ElmAcquisitionState.Stopping
                    ? $"Finalization: Stopping & draining SQLite writer for '{_sessionId}' (not finalized yet)."
                    : $"Finalization: Recording '{_sessionId}' in progress (pending stop & SQLite finalization).";

            case AcquisitionPersistenceState.SessionConfirmedComplete:
                return $"Finalization: Confirmed Complete · Session '{_sessionId}' ({_finalRuntimeState} / {_operationalOutcome}).";

            case AcquisitionPersistenceState.SessionConfirmedIncomplete:
            {
                string reasons = _completenessReasons.IsDefaultOrEmpty
                    ? "unspecified"
                    : string.Join(", ", _completenessReasons);
                string detail = string.IsNullOrWhiteSpace(_failureDetail)
                    ? string.Empty
                    : $" — {_failureDetail}";
                return $"Finalization: Confirmed Incomplete · Session '{_sessionId}' ({_finalRuntimeState} / {_operationalOutcome}; reasons: {reasons}){detail}";
            }

            case AcquisitionPersistenceState.UnconfirmedOrFaulted:
            default:
            {
                string sessionLabel = string.IsNullOrWhiteSpace(_sessionId) ? "(no session)" : $"'{_sessionId}'";
                string detail = string.IsNullOrWhiteSpace(_failureDetail)
                    ? "Session finalization was not confirmed."
                    : _failureDetail;
                return $"Finalization: UNCONFIRMED / FAULTED · Session {sessionLabel} — {detail}";
            }
        }
    }

    private string BuildPersistenceBannerLocked(
        AcquisitionNavigationEligibility navigation,
        bool hasDiscrepancy)
    {
        switch (_persistenceState)
        {
            case AcquisitionPersistenceState.NotStarted:
                return "Persistence: No active capture.";

            case AcquisitionPersistenceState.PreviewOnlyPending:
                return $"Persistence: Preview only (unconfirmed; session-level confirmation pending) · {_livePreviewCount} live preview(s) observed.";

            case AcquisitionPersistenceState.SessionConfirmedComplete:
            {
                int committed = _committedObservationCount ?? 0;
                string baseText = $"Persistence: Session confirmed complete ({committed} obs; session-level confirmation, no per-observation receipt)";
                if (hasDiscrepancy)
                {
                    baseText += $" · Warning: {_livePreviewCount} live preview(s) exceeded {committed} committed obs";
                }

                return baseText + ".";
            }

            case AcquisitionPersistenceState.SessionConfirmedIncomplete:
            {
                int committed = _committedObservationCount ?? 0;
                string reasons = _completenessReasons.IsDefaultOrEmpty
                    ? "none specified"
                    : string.Join(", ", _completenessReasons);
                string text = $"Persistence: Confirmed incomplete prefix ({committed} obs; reasons: {reasons})";
                if (hasDiscrepancy)
                {
                    text += $" · {_livePreviewCount} live preview(s) vs {committed} committed obs (unpersisted preview tail)";
                }

                if ((_knownLostCount ?? 0) > 0 || _hasUnknownLoss == true)
                {
                    text += $" · Loss: known={_knownLostCount ?? 0}, unknown={_hasUnknownLoss == true}";
                }

                if (!navigation.DatabaseFileExists)
                {
                    text += " · No SQLite session file found on disk";
                }

                return text + ".";
            }

            case AcquisitionPersistenceState.UnconfirmedOrFaulted:
            default:
            {
                string text = "Persistence: Unconfirmed / faulted; SQLite state unknown until inspected";
                if (_committedObservationCount.HasValue)
                {
                    text += $" (reported committed count={_committedObservationCount.Value}, confidence={_progressConfidence})";
                }

                if (_livePreviewCount > 0)
                {
                    text += $" · {_livePreviewCount} unconfirmed live preview(s) shown";
                }

                if (!navigation.DatabaseFileExists)
                {
                    text += " · No SQLite session file on disk";
                }

                return text + ".";
            }
        }
    }

    private AcquisitionNavigationEligibility EvaluateNavigationLocked()
    {
        if (!_isTerminal
            || _persistenceState is AcquisitionPersistenceState.NotStarted or AcquisitionPersistenceState.PreviewOnlyPending)
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: false,
                CanInspectEvidence: false,
                CanViewFaults: false,
                DatabaseFileExists: false,
                DatabasePath: null,
                Reason: _persistenceState == AcquisitionPersistenceState.PreviewOnlyPending
                    ? "Navigation disabled while recording or finalization is in progress."
                    : "Navigation disabled until a recording completes.");
        }

        if (string.IsNullOrWhiteSpace(_workspaceRoot) || string.IsNullOrWhiteSpace(_sessionId))
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: false,
                CanInspectEvidence: false,
                CanViewFaults: false,
                DatabaseFileExists: false,
                DatabasePath: null,
                Reason: "No workspace root or session identifier was recorded.");
        }

        string dbPath;
        try
        {
            dbPath = WorkspacePaths.GetDatabasePath(_workspaceRoot, _sessionId);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: false,
                CanInspectEvidence: false,
                CanViewFaults: false,
                DatabaseFileExists: false,
                DatabasePath: null,
                Reason: $"Invalid session path: {ex.Message}");
        }

        bool dbExists = _fileExists(dbPath);
        if (!dbExists)
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: false,
                CanInspectEvidence: false,
                CanViewFaults: false,
                DatabaseFileExists: false,
                DatabasePath: dbPath,
                Reason: "No committed SQLite session file exists on disk at the expected path.");
        }

        if (_persistenceState == AcquisitionPersistenceState.SessionConfirmedComplete)
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: true,
                CanInspectEvidence: true,
                CanViewFaults: true,
                DatabaseFileExists: true,
                DatabasePath: dbPath,
                Reason: $"Confirmed complete SQLite session exists on disk ({_committedObservationCount ?? 0} obs).");
        }

        if (_persistenceState == AcquisitionPersistenceState.SessionConfirmedIncomplete)
        {
            return new AcquisitionNavigationEligibility(
                CanOpenSession: true,
                CanInspectEvidence: true,
                CanViewFaults: true,
                DatabaseFileExists: true,
                DatabasePath: dbPath,
                Reason: $"Confirmed incomplete SQLite prefix exists on disk ({_committedObservationCount ?? 0} obs); replay and inspection will surface completeness warnings.");
        }

        return new AcquisitionNavigationEligibility(
            CanOpenSession: false,
            CanInspectEvidence: false,
            CanViewFaults: false,
            DatabaseFileExists: true,
            DatabasePath: dbPath,
            Reason: "SQLite file exists on disk, but session finalization was not confirmed; inspect or recover the session explicitly before terminal replay.");
    }
}
