using OpenVehicleLab.Core.Diagnostics.Baselines;
using OpenVehicleLab.Core.Diagnostics.Rules;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.GuidedTests;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Desktop;

/// <summary>The Export report button: it saves the open recording as files a person can read or send.</summary>
public partial class MainWindow
{
    /// <summary>What was measured about the adapter, by recording. Kept until the app closes.</summary>
    private readonly Dictionary<string, string> _adapterReports = new(StringComparer.Ordinal);
    /// <summary>The guided test done during a recording, by recording. Kept until the app closes.</summary>
    private readonly Dictionary<string, GuidedTestResult> _guidedTests = new(StringComparer.Ordinal);
    private bool _exportingReport;

    /// <summary>Asks where the new report folder goes. Null when the person cancels.</summary>
    internal Func<string?> PickReportParent { get; set; } = static () =>
    {
        var dialog = new OpenFolderDialog { Title = "Choose where the report folder is created" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    };

    internal Action<string> OpenReportFolder { get; set; } = static folder =>
        Process.Start(new ProcessStartInfo { FileName = folder, UseShellExecute = true })?.Dispose();

    internal IReadOnlyList<DiagnosticSensorCatalogRow> SensorRows => _allSensorRows;

    internal LoadedDiagnosticSession? OpenRecording => _loadedSession;

    internal IReadOnlyList<string> ManualCodes => _manualDtcs;

    private void ShowReportState()
    {
        ExportReportButton.IsEnabled = _loadedSession is not null && !_exportingReport;
        ShowCaseState();
    }

    private async void ExportReportButton_Click(object sender, RoutedEventArgs e) => await ExportReportAsync().ConfigureAwait(true);

    internal async Task ExportReportAsync()
    {
        if (_exportingReport || _loadedSession is not { } session || PickReportParent() is not { } parent)
        {
            return;
        }

        _exportingReport = true;
        ShowReportState();
        FooterStatusText.Text = "Making the report...";
        VehicleDefinitionPack? definition = _activeVehicleDefinition;
        CancellationToken stop = _windowShutdownCts.Token;
        string? adapter = _adapterReports.GetValueOrDefault(session.SessionId);
        bool withDiary = DiaryArea.InReportsBox.IsChecked == true;
        bool wasRead = false;
        try
        {
            bool shown = ProductionRules.Model.Report?.SessionId == session.SessionId;
            RuleThresholdPack? limits = shown ? ProductionRules.Model.AppliedLimits : null;
            BaselineComparisonResult? baseline = Baseline.Model.Result;
            SessionReport report = await Task.Run(() => ReadForReportAsync(session, definition, limits, stop), stop).ConfigureAwait(true)
                with { Baseline = baseline, GuidedTest = _guidedTests.GetValueOrDefault(session.SessionId) };
            wasRead = true;
            (string? diary, string? whyNoDiary) = withDiary ? await Task.Run(() => DiaryForReport(session, stop), stop).ConfigureAwait(true) : default;
            string folder = await Task.Run(() => SessionReportFolder.WriteAsync(report, parent, adapter, diary, stop), stop).ConfigureAwait(true);
            if (_isClosed || _isShuttingDown)
            {
                return;
            }

            FooterStatusText.Text = $"Report saved in '{Path.GetFileName(folder)}'.{whyNoDiary}";
            try
            {
                OpenReportFolder(folder);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                FooterStatusText.Text = $"Report saved in '{folder}'. Windows could not open the folder.{whyNoDiary}";
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The window is closing. Nothing was left behind.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // An error that leaves a button handler would close the app.
            if (wasRead)
            {
                ShowError("Report Not Saved", "The report could not be saved there. Choose another folder, and check that the disk is not full or read-only. The recording was not changed.");
            }
            else
            {
                ShowError("Report Not Made", "The saved recording could not be read. It may have been moved, deleted or damaged. Open it again, then try once more.");
            }
        }
        finally
        {
            _exportingReport = false;
            if (!_isClosed)
            {
                ShowReportState();
            }
        }
    }

    private static Task<SessionReport> ReadForReportAsync(
        LoadedDiagnosticSession session, VehicleDefinitionPack? definition, RuleThresholdPack? limits, CancellationToken stop)
    {
        var store = new SqliteSessionStore(session.WorkspaceRoot);
        return SessionReport.BuildAsync(
            token => store.OpenTerminalSnapshotAsync(session.SessionId, cancellationToken: token),
            session.Snapshot?.CreatedUtc,
            session.Report.VehicleProfile,
            definition,
            limits,
            stop);
    }
}
