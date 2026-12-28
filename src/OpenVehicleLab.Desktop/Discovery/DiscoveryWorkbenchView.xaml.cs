using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Import;

namespace OpenVehicleLab.Desktop.Discovery;

/// <summary>The Expert page over <see cref="DiscoveryWorkbenchModel"/>; it only shows state and passes clicks on.</summary>
public partial class DiscoveryWorkbenchView : UserControl
{
    private LoadedDiagnosticSession? _session;

    public DiscoveryWorkbenchView()
    {
        InitializeComponent();
        BannerText.Text = DiscoveryWorkbenchModel.Banner;
        AnchorBox.ItemsSource = DiscoveryAnchors.Signals;
        AnchorBox.SelectedIndex = 0;
        Model.Changed += (_, _) => Show();
        Show();
    }

    internal DiscoveryWorkbenchModel Model { get; } = new();

    internal Func<string?> PickSignalsetPath { get; set; } = static () =>
    {
        var dialog = new OpenFileDialog { Title = "Choose an OBDb v3 signalset", Filter = "JSON (*.json)|*.json" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    internal Func<string?> PickPackSavePath { get; set; } = static () =>
    {
        var dialog = new SaveFileDialog { Title = "Save the vehicle definition", Filter = "JSON (*.json)|*.json", FileName = "vehicle-pack.v2.json" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>Follows the open recording and the car the person has named.</summary>
    internal void ShowSession(LoadedDiagnosticSession? session, VehicleApplicabilityProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (MakeBox.Text.Length == 0 && ModelBox.Text.Length == 0 && profile != VehicleApplicabilityProfile.Unknown)
        {
            MakeBox.Text = profile.Manufacturer;
            ModelBox.Text = profile.Model;
            YearBox.Text = profile.ModelYear?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (ReferenceEquals(session, _session))
        {
            return;
        }

        _session = session;
        string[] calibrations = session is null || session.Report.CalibrationIds.IsDefault ? []
            : [.. session.Report.CalibrationIds.Where(static c => c.Part == 0x04).Select(static c => c.Value).Distinct()];
        CalibrationBox.ItemsSource = calibrations;
        CalibrationBox.Text = calibrations.FirstOrDefault() ?? string.Empty;
        Model.Clear();
    }

    private void Show()
    {
        StatusText.Text = Model.StatusText;
        CandidateGrid.ItemsSource = Model.Candidates;
        IReadOnlyList<ObdbImportRow> rows = Model.ImportRows;
        ImportGrid.ItemsSource = rows;
        string? chosen = SignalBox.SelectedItem as string;
        string[] signals = [.. rows.Where(static r => r.SignalId.Length > 0).Select(static r => r.SignalId)];
        SignalBox.ItemsSource = signals;
        SignalBox.SelectedItem = signals.Contains(chosen) ? chosen : signals.FirstOrDefault();
        ShowButtons();
    }

    private void ShowButtons()
    {
        FindButton.IsEnabled = _session is not null && !Model.IsBusy;
        ImportButton.IsEnabled = !Model.IsBusy;
        CheckButton.IsEnabled = _session is not null && !Model.IsBusy && SignalBox.SelectedItem is not null;
        SaveButton.IsEnabled = Model.CanSave && !Model.IsBusy;
    }

    private void ChoiceChanged(object sender, SelectionChangedEventArgs e) => ShowButtons();

    private async void FindClicked(object sender, RoutedEventArgs e)
    {
        if (_session is { } session)
        {
            await Model.FindCandidatesAsync(session).ConfigureAwait(true);
        }
    }

    private async void ImportClicked(object sender, RoutedEventArgs e)
    {
        string make = MakeBox.Text.Trim();
        string model = ModelBox.Text.Trim();
        if (make.Length == 0 || model.Length == 0)
        {
            StatusText.Text = "Enter the make and model the signalset is for.";
            return;
        }

        int? year = int.TryParse(YearBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int typed) ? typed : null;
        if (year is null && YearBox.Text.Trim().Length > 0)
        {
            StatusText.Text = "Enter the year as four digits, or leave it empty.";
            return;
        }

        if (PickSignalsetPath() is { } path)
        {
            await Model.ImportAsync(path, new ObdbImportOptions(make, model, year)).ConfigureAwait(true);
        }
    }

    private async void CheckClicked(object sender, RoutedEventArgs e)
    {
        if (_session is { } session)
        {
            await Model.CheckAsync(
                session, SignalBox.SelectedItem as string ?? string.Empty, AnchorBox.SelectedItem as string ?? string.Empty, CalibrationBox.Text)
                .ConfigureAwait(true);
        }
    }

    private void SaveClicked(object sender, RoutedEventArgs e)
    {
        if (PickPackSavePath() is { } path)
        {
            Model.Save(path);
        }
    }
}
