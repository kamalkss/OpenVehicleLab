using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenVehicleLab.Desktop.CaseArchive;

namespace OpenVehicleLab.Desktop;

/// <summary>The case archive buttons: save the open recording as one checkable file, and check such a file.</summary>
public partial class MainWindow
{
    private const string CaseFilter = "Case archive (*.ovlcase.zip)|*.ovlcase.zip|All files (*.*)|*.*";

    private bool _exportingCase;

    /// <summary>Asks where the case goes. Null when the person cancels.</summary>
    internal Func<string?> PickCaseSavePath { get; set; } = static () =>
    {
        var dialog = new SaveFileDialog { Title = "Save the case archive", FileName = "case.ovlcase.zip", DefaultExt = ".ovlcase.zip", AddExtension = true, Filter = CaseFilter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>Asks which case to check. Null when the person cancels.</summary>
    internal Func<string?> PickCaseOpenPath { get; set; } = static () =>
    {
        var dialog = new OpenFileDialog { Title = "Choose a case archive to check", Filter = CaseFilter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>Null shows the dialog of this window.</summary>
    internal Action<CaseArchiveVerificationModel>? ShowCaseVerification { get; set; }

    private void ShowCaseState() => ExportCaseButton.IsEnabled = _loadedSession is not null && !_exportingCase;

    private async void ExportCaseButton_Click(object sender, RoutedEventArgs e) => await ExportCaseAsync().ConfigureAwait(true);

    private async void VerifyCaseButton_Click(object sender, RoutedEventArgs e)
    {
        if (PickCaseOpenPath() is { } path)
        {
            await ShowCaseCheckAsync(path).ConfigureAwait(true);
        }
    }

    internal async Task ExportCaseAsync()
    {
        if (_exportingCase || _loadedSession is not { } session || PickCaseSavePath() is not { } path)
        {
            return;
        }

        _exportingCase = true;
        ShowCaseState();
        FooterStatusText.Text = "Making the case archive...";
        bool shown = ProductionRules.Model.Report?.SessionId == session.SessionId;
        var service = new CaseArchiveExportService
        {
            Definition = _activeVehicleDefinition,
            Limits = shown ? ProductionRules.Model.AppliedLimits : null,
            Baseline = Baseline.Model.Result,
            GuidedTest = _guidedTests.GetValueOrDefault(session.SessionId),
        };
        CancellationToken stop = _windowShutdownCts.Token;
        try
        {
            CaseArchiveExportResult result = await Task.Run(() => service.ExportAsync(session, path, stop), stop).ConfigureAwait(true);
            if (!_isClosed && !_isShuttingDown)
            {
                FooterStatusText.Text = $"Case saved as '{Path.GetFileName(result.Path)}'. Manifest SHA-256: {result.ManifestSha256}";
                await ShowCaseCheckAsync(result.Path).ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // The window is closing. The archive is written whole or not at all.
        }
        catch (InvalidOperationException ex)
        {
            // The writer refuses what is not safe to share, and names the entry only.
            ShowError("Case Not Saved", $"Nothing was written. {ex.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowError("Case Not Saved", "The case archive could not be made. Check that the recording can still be opened and that the disk is not full or read-only.");
        }
        finally
        {
            _exportingCase = false;
            if (!_isClosed)
            {
                ShowCaseState();
            }
        }
    }

    private async Task ShowCaseCheckAsync(string path)
    {
        CaseArchiveVerificationModel model = await Task.Run(() => CaseArchiveVerificationModel.Load(path)).ConfigureAwait(true);
        if (_isClosed)
        {
            return;
        }

        if (ShowCaseVerification is { } show)
        {
            show(model);
            return;
        }

        try
        {
            new CaseArchiveVerifyDialog(model) { Owner = this, Resources = Resources }.ShowDialog();
        }
        catch (Win32Exception)
        {
            FooterStatusText.Text = model.StatusHeadline;
        }
    }
}
