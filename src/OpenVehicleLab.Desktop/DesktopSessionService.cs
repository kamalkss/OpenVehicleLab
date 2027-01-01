using System.IO;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CarFiles;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Desktop.Sessions;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop;

/// <summary>
/// Direct read-only SQLite session discovery/replay service and offline synthetic demo generator for WPF.
/// Never invokes CLI subprocesses and never accesses physical serial or CAN hardware.
/// </summary>
public sealed class DesktopSessionService
{
    public static IReadOnlyList<string> ListSessionIds(string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        string normalizedRoot = SessionReference.NormalizeWorkspaceRoot(workspaceRoot);
        string sessionsDir = Path.Combine(normalizedRoot, "sessions");
        if (!Directory.Exists(sessionsDir))
        {
            return [];
        }

        var ids = new List<string>();
        foreach (string dir in Directory.EnumerateDirectories(sessionsDir))
        {
            string sessionId = Path.GetFileName(dir);
            if (!SessionReference.IsValidSessionId(sessionId))
            {
                continue;
            }

            string dbPath = Path.Combine(dir, WorkspacePaths.DatabaseFileName);
            if (File.Exists(dbPath))
            {
                ids.Add(sessionId);
            }
        }

        ids.Sort(StringComparer.Ordinal);
        return ids;
    }

    public static IReadOnlyList<SessionReference> ListSessionReferences(string workspaceRoot)
    {
        string normalizedRoot = SessionReference.NormalizeWorkspaceRoot(workspaceRoot);
        IReadOnlyList<string> ids = ListSessionIds(normalizedRoot);
        if (ids.Count == 0)
        {
            return [];
        }

        var references = new List<SessionReference>(ids.Count);
        foreach (string sessionId in ids)
        {
            references.Add(new SessionReference(normalizedRoot, sessionId));
        }

        return references;
    }

    public static Task<LoadedDiagnosticSession> OpenSessionReadOnlyAsync(
        string workspaceRoot,
        string sessionId,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        CancellationToken cancellationToken = default) =>
        OpenSessionReadOnlyAsync(workspaceRoot, sessionId, vehicleProfile, manualDtcs, vehicleDefinition: null, cancellationToken);

    public static Task<LoadedDiagnosticSession> OpenSessionReadOnlyAsync(
        string workspaceRoot,
        string sessionId,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        VehicleDefinitionPack? vehicleDefinition,
        CancellationToken cancellationToken = default) =>
        OpenSessionReadOnlyAsync(workspaceRoot, sessionId, vehicleProfile, manualDtcs, vehicleDefinition, sampleWindow: null, recognizeCar: false, cancellationToken);

    /// <param name="recognizeCar">Use the car the recording itself names, when it names one, instead of <paramref name="vehicleProfile"/>.</param>
    public static async Task<LoadedDiagnosticSession> OpenSessionReadOnlyAsync(
        string workspaceRoot,
        string sessionId,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        VehicleDefinitionPack? vehicleDefinition,
        DiagnosticReplayWindow? sampleWindow,
        bool recognizeCar,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var store = new SqliteSessionStore(workspaceRoot);
        SessionInspectionSnapshot snapshot = await store.InspectAsync(sessionId, cancellationToken).ConfigureAwait(false);
        ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId, readBatchSize: 256, cancellationToken).ConfigureAwait(false);
        try
        {
            if (recognizeCar && CarKnowledge.FromScenario(snapshot.Provenance.ScenarioId) is { } car)
            {
                vehicleProfile = car.ToProfile();
            }

            else if (recognizeCar && CarBrandFamilies.ProfileFromScenario(snapshot.Provenance.ScenarioId) is { } generic)
            {
                vehicleProfile = generic;
            }

            // A person's "no car" stays "no car".
            vehicleProfile ??= VehicleApplicabilityProfile.Unknown;
            DiagnosticInvestigationReport report = await DiagnosticSessionReplay
                .InvestigateSessionAsync(reader, vehicleProfile, manualDtcs, vehicleDefinition, sampleWindow, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return new LoadedDiagnosticSession(workspaceRoot, sessionId, snapshot, report);
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Read-only raw CAN projection of one committed session. Independent of <see cref="OpenSessionReadOnlyAsync(string, string, VehicleApplicabilityProfile?, IEnumerable{string}?, CancellationToken)"/>
    /// so ordinary OBD investigation results are unaffected. Constructs no physical adapter.
    /// </summary>
    public static async Task<CanFrameProjection> OpenCanFramesReadOnlyAsync(
        string workspaceRoot,
        string sessionId,
        CanFrameProjectionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var store = new SqliteSessionStore(workspaceRoot);
        ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId, readBatchSize: 256, cancellationToken).ConfigureAwait(false);
        try
        {
            return await CanFrameProjection.BuildAsync(reader, options, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Writes the CAN data frames of one committed session as SavvyCAN files into a folder that must not exist yet.</summary>
    public static async Task<SavvyCanExportResult> ExportSavvyCanAsync(
        string workspaceRoot,
        string sessionId,
        string outputDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        var store = new SqliteSessionStore(workspaceRoot);
        ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(sessionId, readBatchSize: 256, cancellationToken).ConfigureAwait(false);
        try
        {
            return await SavvyCanCsvExporter.ExportAsync(reader, outputDirectory, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await reader.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Records the deterministic synthetic raw CAN scenario into a new session of the workspace and returns its id.</summary>
    public static async Task<string> RecordSyntheticCanSessionAsync(string workspaceRoot, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        Directory.CreateDirectory(workspaceRoot);
        string sessionId = $"demo-can-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var store = new SqliteSessionStore(workspaceRoot);
        await using var source = new SyntheticCanRawReplaySource();
        RecordingResult recording = await RecordingCoordinator
            .RecordAsync(source, store, RecordingOptions.Default, sessionId, cancellationToken)
            .ConfigureAwait(false);
        if (!recording.FinalizationConfirmed)
        {
            throw new IOException($"Synthetic CAN session '{sessionId}' failed to finalize cleanly: {recording.FailureDetail}");
        }

        return sessionId;
    }

    public static async Task<LoadedDiagnosticSession> CreateAndOpenSyntheticDemoAsync(
        string? workspaceRoot,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        bool multiPointTimeSeries = true,
        CancellationToken cancellationToken = default)
    {
        string effectiveWorkspace = string.IsNullOrWhiteSpace(workspaceRoot)
            ? Path.Combine(Path.GetTempPath(), "ovl-desktop-demo")
            : workspaceRoot;
        Directory.CreateDirectory(effectiveWorkspace);

        string sessionId = $"demo-obd-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var store = new SqliteSessionStore(effectiveWorkspace);
        await using OpenVehicleLab.Core.Acquisition.IObservationSource source = multiPointTimeSeries
            ? new SyntheticObdTimeSeriesSource()
            : new SyntheticObdDiagnosticSource();
        RecordingResult recording = await RecordingCoordinator
            .RecordAsync(source, store, RecordingOptions.Default, sessionId, cancellationToken)
            .ConfigureAwait(false);
        if (!recording.FinalizationConfirmed)
        {
            throw new IOException($"Synthetic demo session '{sessionId}' failed to finalize cleanly: {recording.FailureDetail}");
        }

        return await OpenSessionReadOnlyAsync(effectiveWorkspace, sessionId, vehicleProfile, manualDtcs, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<LoadedDiagnosticSession> CreateAndOpenSyntheticEnhancedDemoAsync(
        string? workspaceRoot,
        VehicleApplicabilityProfile? vehicleProfile,
        IEnumerable<string>? manualDtcs,
        VehicleDefinitionPack? vehicleDefinition,
        CancellationToken cancellationToken = default)
    {
        string effectiveWorkspace = string.IsNullOrWhiteSpace(workspaceRoot)
            ? Path.Combine(Path.GetTempPath(), "ovl-desktop-demo")
            : workspaceRoot;
        Directory.CreateDirectory(effectiveWorkspace);

        string sessionId = $"demo-uds-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";
        var store = new SqliteSessionStore(effectiveWorkspace);
        await using var source = new SyntheticEnhancedDiagnosticSource();
        RecordingResult recording = await RecordingCoordinator
            .RecordAsync(source, store, RecordingOptions.Default, sessionId, cancellationToken)
            .ConfigureAwait(false);
        if (!recording.FinalizationConfirmed)
        {
            throw new IOException($"Synthetic enhanced demo session '{sessionId}' failed to finalize cleanly: {recording.FailureDetail}");
        }

        return await OpenSessionReadOnlyAsync(effectiveWorkspace, sessionId, vehicleProfile, manualDtcs, vehicleDefinition, cancellationToken)
            .ConfigureAwait(false);
    }

    public static async Task<(RecordingResult Recording, LoadedDiagnosticSession? Loaded)> ImportCsvAsync(
        string workspaceRoot,
        string sessionId,
        CsvImportOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(options);

        Directory.CreateDirectory(workspaceRoot);
        var store = new SqliteSessionStore(workspaceRoot);
        await using var source = new CsvImportObservationSource(options);
        RecordingResult recording = await RecordingCoordinator
            .RecordAsync(source, store, RecordingOptions.Default, sessionId, cancellationToken)
            .ConfigureAwait(false);

        if (!recording.FinalizationConfirmed)
        {
            return (recording, null);
        }

        LoadedDiagnosticSession loaded = await OpenSessionReadOnlyAsync(
            workspaceRoot,
            sessionId,
            vehicleProfile: null,
            manualDtcs: null,
            cancellationToken).ConfigureAwait(false);
        return (recording, loaded);
    }

    public static bool TryResolveFromDatabaseFile(string sqliteFilePath, out string workspaceRoot, out string sessionId)
    {
        workspaceRoot = string.Empty;
        sessionId = string.Empty;
        if (string.IsNullOrWhiteSpace(sqliteFilePath))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(sqliteFilePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(fullPath), WorkspacePaths.DatabaseFileName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string? sessionDir = Path.GetDirectoryName(fullPath);
        string? sessionsFolder = sessionDir is null ? null : Path.GetDirectoryName(sessionDir);
        string? root = sessionsFolder is null ? null : Path.GetDirectoryName(sessionsFolder);
        if (sessionDir is null || sessionsFolder is null || root is null)
        {
            return false;
        }

        if (!string.Equals(Path.GetFileName(sessionsFolder), "sessions", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string candidateSessionId = Path.GetFileName(sessionDir);
        if (!SessionReference.IsValidSessionId(candidateSessionId))
        {
            return false;
        }

        sessionId = WorkspacePaths.ValidateSessionId(candidateSessionId);
        workspaceRoot = SessionReference.NormalizeWorkspaceRoot(root);
        return true;
    }
}
