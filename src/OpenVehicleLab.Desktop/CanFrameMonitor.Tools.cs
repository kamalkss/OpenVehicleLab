using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using OpenVehicleLab.Desktop.Can;

namespace OpenVehicleLab.Desktop;

/// <summary>Buttons of the by-ID view, the DBC overlay and the export. No state is kept here.</summary>
public partial class CanFrameMonitor
{
    private const string NoDecoderNote = "Raw bytes only. No decoder is applied, so no signal meaning is implied. Physical live mode is locked.";
    private const string DecoderNote = "Signals below come from the DBC file you loaded. Nobody has confirmed that it fits this recording. Physical live mode is locked.";

    /// <summary>Asks for a DBC file. Null when the person cancels.</summary>
    internal Func<string?> PickDbcFile { get; set; } = static () =>
    {
        var dialog = new OpenFileDialog { Title = "Load DBC definitions", Filter = "DBC files (*.dbc)|*.dbc|All files (*.*)|*.*" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>Asks where the new export folder goes. Null when the person cancels.</summary>
    internal Func<string?> PickExportParent { get; set; } = static () =>
    {
        var dialog = new OpenFolderDialog { Title = "Choose where the new export folder is created" };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    };

    internal async Task LoadDbcAsync()
    {
        if (PickDbcFile() is { } path)
        {
            await _model.LoadDbcAsync(path).ConfigureAwait(true);
        }
    }

    internal async Task ExportAsync()
    {
        if (_model.LoadedSessionId is not { } session || PickExportParent() is not { } parent)
        {
            return;
        }

        string folder = Path.Combine(parent, string.Create(CultureInfo.InvariantCulture, $"savvycan-{session}-{DateTime.UtcNow:yyyyMMdd-HHmmss}"));
        ExportButton.IsEnabled = false;
        ExportText.Text = "Exporting...";
        ExportText.Visibility = Visibility.Visible;
        try
        {
            await _model.ExportSavvyCanAsync(folder).ConfigureAwait(true);
        }
        finally
        {
            Render();
        }
    }

    private void OnIdSelected(CanIdKey id)
    {
        if (!_rendering)
        {
            _model.SelectId(id);
        }
    }

    private void StreamModeClicked(object sender, RoutedEventArgs e) => _model.ShowById(false);

    private void ByIdModeClicked(object sender, RoutedEventArgs e) => _model.ShowById(true);

    private async void LoadDbcClicked(object sender, RoutedEventArgs e) => await LoadDbcAsync().ConfigureAwait(true);

    private void ClearDbcClicked(object sender, RoutedEventArgs e) => _model.ClearDbc();

    private async void ExportClicked(object sender, RoutedEventArgs e) => await ExportAsync().ConfigureAwait(true);

    private void StepStartClicked(object sender, RoutedEventArgs e) => _model.MoveTo(1);

    private async void StepBackClicked(object sender, RoutedEventArgs e) => await _model.StepAsync(-1).ConfigureAwait(true);

    private async void StepForwardClicked(object sender, RoutedEventArgs e) => await _model.StepAsync(1).ConfigureAwait(true);

    private void StepEndClicked(object sender, RoutedEventArgs e) => _model.MoveTo(_model.ById.RowCount);

    private void PositionChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_rendering && IsInitialized)
        {
            _model.MoveTo((int)Math.Round(e.NewValue));
        }
    }

    private void RenderTools()
    {
        bool byId = _model.IsById;
        StreamModeButton.Style = (Style)FindResource(byId ? "Segment" : "SegmentOn");
        ByIdModeButton.Style = (Style)FindResource(byId ? "SegmentOn" : "Segment");
        System.Windows.Automation.AutomationProperties.SetItemStatus(StreamModeButton, byId ? string.Empty : "Shown now");
        System.Windows.Automation.AutomationProperties.SetItemStatus(ByIdModeButton, byId ? "Shown now" : string.Empty);
        ByIdPanel.Visibility = Shown(byId);
        KeysGrid.Visibility = FramesGrid.Visibility = FrameDetailPanel.Visibility = PagePanel.Visibility = Shown(!byId);
        if (byId)
        {
            IdTable.Show(_model.IdRows);
            LiveNoteText.Visibility = Shown(_model.IsLive);
            StepPanel.Visibility = Shown(_model.ById.RowCount > 0);
            PositionSlider.Maximum = Math.Max(1, _model.ById.RowCount);
            PositionSlider.Value = Math.Max(1, _model.ById.Position);
            PositionText.Text = _model.ById.PositionText;
        }

        DecoderNoteText.Text = _model.HasDbc ? DecoderNote : NoDecoderNote;
        DbcText.Text = _model.DbcStatus;
        DbcMessagesText.Text = string.Join(Environment.NewLine, _model.DbcMessages);
        DbcMessagesText.Visibility = Shown(_model.DbcMessages.Count > 0);
        ClearDbcButton.Visibility = SignalsPanel.Visibility = Shown(_model.HasDbc);
        SignalsHeaderText.Text = _model.SignalsHeader;
        SignalsGrid.ItemsSource = _model.Signals;
        SignalsGrid.Visibility = Shown(_model.Signals.Count > 0);
        ExportButton.IsEnabled = _model.LoadedSessionId is not null;
        ExportText.Text = _model.ExportStatus;
        ExportText.Visibility = Shown(_model.ExportStatus.Length > 0);
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
