using System.Windows;
using System.Windows.Controls;

namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>The open recording against earlier healthy ones of the same car. The warning about old faults is always visible.</summary>
public partial class BaselineView : UserControl
{
    private string? _slotShownFor;

    public BaselineView()
    {
        InitializeComponent();
        DisclosureText.Text = $"⚠ {BaselineModel.Disclosure}";
        Model.Changed += (_, _) => Render();
        ShowHealthyState(isMarked: false, canMark: false, "Open a recording first.");
        Render();
    }

    public BaselineModel Model { get; } = new();

    public GarageSlotSelectionModel Slot { get; } = new();

    public bool IsMarkedHealthy { get; private set; }

    internal Action? CompareRequested { get; set; }

    internal Action? HealthyToggleRequested { get; set; }

    /// <summary>Opens a saved record of the open recording.</summary>
    internal Action<long>? OpenEvidence { get; set; }

    /// <summary>
    /// Shows the label that was stored with a newly opened recording. A recording without one keeps the typed label,
    /// which belongs to the car the person is working on.
    /// </summary>
    internal void ShowStoredSlot(string sessionKey, string? storedSlot)
    {
        if (sessionKey != _slotShownFor)
        {
            _slotShownFor = sessionKey;
            SlotBox.Text = storedSlot ?? SlotBox.Text;
        }
    }

    public void ShowHealthyState(bool isMarked, bool canMark, string text)
    {
        IsMarkedHealthy = isMarked;
        HealthyButton.Content = isMarked ? "Remove healthy mark" : "Mark this recording as healthy";
        HealthyButton.IsEnabled = canMark;
        HealthyStateText.Text = text;
    }

    private void SlotEdited(object sender, TextChangedEventArgs e)
    {
        Slot.Edit(SlotBox.Text);
        SlotProblemText.Text = Slot.Problem ?? string.Empty;
        SlotProblemText.Visibility = Slot.Problem is null ? Visibility.Collapsed : Visibility.Visible;
        Model.Clear(); // An earlier answer was for another car.
    }

    private void CompareClicked(object sender, RoutedEventArgs e) => CompareRequested?.Invoke();

    private void HealthyClicked(object sender, RoutedEventArgs e) => HealthyToggleRequested?.Invoke();

    private void EvidenceClicked(object sender, RoutedEventArgs e)
    {
        if (DriftGrid.SelectedItem is BaselineDriftRow { EvidenceAppendIndices: { IsEmpty: false } records })
        {
            OpenEvidence?.Invoke(records[0]);
        }
    }

    private void DriftSelected(object sender, SelectionChangedEventArgs e)
    {
        var row = DriftGrid.SelectedItem as BaselineDriftRow;
        DriftDetailText.Text = row?.Reason ?? string.Empty;
        DriftDetailText.ToolTip = row is null ? null : string.Join("\n", row.Limitations.Prepend(row.Reason));
        EvidenceButton.IsEnabled = row is { EvidenceAppendIndices.IsEmpty: false };
    }

    private void Render()
    {
        StatusText.Text = Model.StatusText;
        CompareButton.IsEnabled = !Model.IsBusy;
        DriftGrid.ItemsSource = Model.Drift;
        DriftGrid.SelectedIndex = Model.Drift.Count > 0 ? 0 : -1;
        ExcludedGrid.ItemsSource = Model.Excluded;
        NotesList.ItemsSource = Model.Notes.Concat(Model.Limitations).Distinct().ToArray();
    }
}
