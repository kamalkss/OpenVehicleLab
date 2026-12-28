using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop.CaseArchive;

/// <summary>Saves the open recording as a share-safe case archive.</summary>
public sealed class CaseArchiveExportService
{
    /// <summary>The loaded car definition and cited limits, so that the case says what the window says.</summary>
    public VehicleDefinitionPack? Definition { get; init; }

    public RuleThresholdPack? Limits { get; init; }

    public BaselineComparisonResult? Baseline { get; init; }

    public GuidedTestResult? GuidedTest { get; init; }

    /// <summary>Writes the archive, replacing a file of that name: the save dialog has asked about it.</summary>
    /// <exception cref="InvalidOperationException">An entry is not safe to share. Nothing is written.</exception>
    public async Task<CaseArchiveExportResult> ExportAsync(
        LoadedDiagnosticSession session, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var store = new SqliteSessionStore(session.WorkspaceRoot);
        SessionReport report = await SessionReport.BuildAsync(
            token => store.OpenTerminalSnapshotAsync(session.SessionId, cancellationToken: token),
            session.Snapshot?.CreatedUtc,
            session.Report.VehicleProfile,
            Definition,
            Limits,
            cancellationToken).ConfigureAwait(false);
        report = report with { Baseline = Baseline, GuidedTest = GuidedTest };
        string manifest = CaseArchiveFileWriter.Write(
            path, SessionCaseBuilder.Build(report, session.SessionId, AppVersion.Current, DateTimeOffset.UtcNow), overwrite: true);
        return new CaseArchiveExportResult(path, manifest);
    }
}
