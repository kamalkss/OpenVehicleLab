using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Findings;

/// <summary>The calculated signals of the open recording, each with a value or the reason why there is none.</summary>
public partial class DerivedSignalsView : UserControl
{
    public DerivedSignalsView() => InitializeComponent();

    /// <summary>Opens a saved record of the open recording.</summary>
    internal Action<long>? OpenEvidence { get; set; }

    public void Show(DiagnosticInvestigationReport report) => SignalsGrid.ItemsSource = DerivedSignalRow.From(report);

    private void SignalSelected(object sender, SelectionChangedEventArgs e) =>
        EvidenceButton.IsEnabled = SignalsGrid.SelectedItem is DerivedSignalRow { EvidenceAppendIndices.IsEmpty: false };

    private void EvidenceClicked(object sender, RoutedEventArgs e)
    {
        if (SignalsGrid.SelectedItem is DerivedSignalRow { EvidenceAppendIndices: { IsEmpty: false } records })
        {
            OpenEvidence?.Invoke(records[0]);
        }
    }
}
