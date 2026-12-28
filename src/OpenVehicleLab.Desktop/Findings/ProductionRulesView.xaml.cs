using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using OpenVehicleLab.Desktop.LimitsStudio;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>Findings of the production rules, the rules that gave no answer, and the cited limits in use. Read-only.</summary>
public partial class ProductionRulesView : UserControl
{
    private const int MostLinks = 24;

    private bool _showsNotAssessed;

    public ProductionRulesView()
    {
        InitializeComponent();
        ShowLimitsStudio = ShowDialogFor;
        Model.Changed += (_, _) => Render();
        Render();
    }

    public ProductionRulesModel Model { get; } = new();

    /// <summary>Opens a saved record of the open recording.</summary>
    internal Action<long>? OpenEvidence { get; set; }

    /// <summary>Asks for a limit file. Null when the person cancels.</summary>
    internal Func<string?> PickLimitsFile { get; set; } = static () =>
    {
        var dialog = new OpenFileDialog { Title = "Load cited rule limits", Filter = "Threshold pack (*.json)|*.json|All files (*.*)|*.*" };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    };

    /// <summary>Where the limits of the car the window shows are kept, or null when it shows no car.</summary>
    internal Func<string?> ActiveCarLimitsPath { get; set; } = static () => null;

    /// <summary>Lets the person edit the limits. True when the saved file changed.</summary>
    internal Func<LimitsStudioModel, string, bool> ShowLimitsStudio { get; set; }

    internal async Task EditLimitsAsync()
    {
        if (ActiveCarLimitsPath() is not { } path || !ShowLimitsStudio(LimitsStudioModel.Load(path), path))
        {
            return;
        }

        if (File.Exists(path))
        {
            await Model.LoadLimitsAsync(path).ConfigureAwait(true);
        }
        else if (Model.LimitsPath == path)
        {
            await Model.RemoveLimitsAsync().ConfigureAwait(true);
        }
    }

    private bool ShowDialogFor(LimitsStudioModel model, string path)
    {
        Window? owner = Window.GetWindow(this);
        var dialog = new LimitsStudioDialog(model, path) { Owner = owner };
        if (owner is not null)
        {
            dialog.Resources = owner.Resources;
        }

        return dialog.ShowDialog() == true;
    }

    private async void EditLimitsClicked(object sender, RoutedEventArgs e) => await EditLimitsAsync().ConfigureAwait(true);

    internal async Task LoadLimitsAsync()
    {
        if (PickLimitsFile() is { } path)
        {
            await Model.LoadLimitsAsync(path).ConfigureAwait(true);
        }
    }

    private async void LoadLimitsClicked(object sender, RoutedEventArgs e) => await LoadLimitsAsync().ConfigureAwait(true);

    private async void RemoveLimitsClicked(object sender, RoutedEventArgs e) => await Model.RemoveLimitsAsync().ConfigureAwait(true);

    private void FindingsModeClicked(object sender, RoutedEventArgs e) => ShowMode(notAssessed: false);

    private void NotAssessedModeClicked(object sender, RoutedEventArgs e) => ShowMode(notAssessed: true);

    private void ShowMode(bool notAssessed)
    {
        _showsNotAssessed = notAssessed;
        RenderMode();
    }

    private void EvidenceClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: long index })
        {
            OpenEvidence?.Invoke(index);
        }
    }

    private void FindingSelected(object sender, SelectionChangedEventArgs e)
    {
        var finding = FindingsGrid.SelectedItem as ProductionFindingRow;
        DetailPanel.DataContext = finding;
        ImmutableArray<long> records = finding?.EvidenceAppendIndices ?? [];
        EvidenceList.ItemsSource = records.Take(MostLinks).ToArray();
        EvidenceNoteText.Text = finding?.EvidenceNote + (records.Length > MostLinks
            ? string.Create(CultureInfo.InvariantCulture, $" The first {MostLinks} are linked here.")
            : string.Empty);
    }

    private void Render()
    {
        FindingsGrid.ItemsSource = Model.Findings;
        FindingsGrid.SelectedIndex = Model.Findings.Count > 0 ? 0 : -1;
        FindingsContent.Visibility = Shown(Model.Findings.Count > 0);
        EmptyText.Visibility = Shown(Model.Findings.Count == 0);
        EmptyText.Text = $"{Model.FindingsNote}\n{Model.Summary}";
        NotAssessedGrid.ItemsSource = Model.NotAssessed;
        FindingsModeButton.Content = string.Create(CultureInfo.InvariantCulture, $"Findings ({Model.Findings.Count})");
        NotAssessedModeButton.Content = string.Create(CultureInfo.InvariantCulture, $"Not assessed and off ({Model.NotAssessed.Count})");
        LimitStatusText.Text = Model.LimitStatus;
        RemoveLimitsButton.IsEnabled = Model.HasLimits;
        ErrorList.ItemsSource = Model.LimitErrors;
        ErrorPanel.Visibility = Shown(Model.LimitErrors.Count > 0);
        RenderMode();
    }

    private void RenderMode()
    {
        FindingsPanel.Visibility = Shown(!_showsNotAssessed);
        NotAssessedPanel.Visibility = Shown(_showsNotAssessed);
        FindingsModeButton.SetResourceReference(StyleProperty, _showsNotAssessed ? "Segment" : "SegmentOn");
        NotAssessedModeButton.SetResourceReference(StyleProperty, _showsNotAssessed ? "SegmentOn" : "Segment");
        AutomationProperties.SetItemStatus(FindingsModeButton, _showsNotAssessed ? string.Empty : "Shown now");
        AutomationProperties.SetItemStatus(NotAssessedModeButton, _showsNotAssessed ? "Shown now" : string.Empty);
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
}
