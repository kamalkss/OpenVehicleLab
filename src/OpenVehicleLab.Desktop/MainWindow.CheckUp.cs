using System.Windows;
using System.Windows.Controls;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.CheckUp;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Desktop.CheckUp;

namespace OpenVehicleLab.Desktop;

/// <summary>The Check-up page: it follows the open recording, and its details open in the technical pages.</summary>
public partial class MainWindow
{
    private SessionInspectionSnapshot? _checkUpSnapshot;

    internal CheckUpView CheckUpPanel => CheckUpArea;

    private void InitializeCheckUp()
    {
        CheckUpArea.DetailsWanted = ShowCheckUpDetails;
        CheckUpArea.BackWanted = () => MainTabs.SelectedItem = MonitorTab;

        // The rules run again when limits are loaded, and the page must say the same as the rules.
        ProductionRules.Model.Changed += (_, _) => ShowCheckUp();
        Baseline.Model.Changed += (_, _) => ShowCheckUp();
    }

    private void ShowCheckUp()
    {
        if (ProductionRules.Model.Report is not { } report || (_checkUpSnapshot is null && report.ReportedDtcs.IsDefaultOrEmpty))
        {
            CheckUpArea.ShowNothing();
            return;
        }

        CheckUpArea.Show(CheckUpBuilder.Build(
            report with { ProductionRules = ProductionRules.Model.Result },
            _checkUpSnapshot is { } snapshot ? ShareSafeSummary.DescribeSource(snapshot.Provenance) : "no recording, only codes typed in by you",
            (_checkUpSnapshot?.Completeness ?? Core.Quality.CompletenessStatus.Complete).ToString(),
            ProductionRules.Model.AppliedLimits,
            Baseline.Model.Result));
    }

    /// <summary>For the end of a reading. A person who went to another page in the meantime stays there.</summary>
    internal void OpenCheckUpAfterReading()
    {
        if (ReferenceEquals(MainTabs.SelectedItem, MonitorTab))
        {
            CheckUpArea.BackButton.Visibility = Visibility.Visible;
            MainTabs.SelectedItem = CheckUpTab;
        }
    }

    private void ShowCheckUpDetails(CheckUpItem item)
    {
        LookInExpert(CheckUpTab);
        switch (item.Place)
        {
            case CheckUpPlace.Fault:
                MainTabs.SelectedItem = FaultTab;
                SelectFaultCode(item.Subject!);
                break;
            case CheckUpPlace.Findings:
                MainTabs.SelectedItem = FaultTab;
                ((TabItem)ProductionRules.Parent).IsSelected = true;
                break;
            case CheckUpPlace.Sensor:
                SelectSensor(row => row.SignalId == item.Subject && row.FrameNumber is null
                    && (item.Module is null || item.Module.Contains(row.SourceEcu, StringComparison.OrdinalIgnoreCase)));
                break;
        }
    }

    /// <summary>Opens the sensor table without filters, at the first row that fits.</summary>
    private void SelectSensor(Predicate<DiagnosticSensorCatalogRow> fits)
    {
        MainTabs.SelectedItem = SensorTab;
        SensorSearchBox.Text = string.Empty;
        SensorSystemFilter.SelectedIndex = 0;
        SensorAvailabilityFilter.SelectedIndex = 0;
        ApplySensorFilters();
        if (SensorsGrid.Items.OfType<DiagnosticSensorCatalogRow>().FirstOrDefault(row => fits(row)) is { } match)
        {
            SensorsGrid.SelectedItem = match;
            SensorsGrid.ScrollIntoView(match);
        }
    }
}
