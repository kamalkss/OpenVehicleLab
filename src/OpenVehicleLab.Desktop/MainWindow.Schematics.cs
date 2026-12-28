using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Baselines;

namespace OpenVehicleLab.Desktop;

/// <summary>Keeps the visual map and the wiki on the open recording, and carries their links to the other pages.</summary>
public partial class MainWindow
{
    private bool _renderingReport;

    private void InitializeSchematics()
    {
        SystemMap.WikiWanted = OpenWikiTopic;
        SystemMap.PlotWanted = PlotInReplay;
        Wiki.PlotWanted = PlotInReplay;

        // Loaded limits and a comparison change what a part shows.
        ProductionRules.Model.Changed += (_, _) => ShowSchematics();
        Baseline.Model.Changed += (_, _) => ShowSchematics();
    }

    private void ShowSchematics()
    {
        // While a report is being put on the pages, the car and the sensor list are still those of the one before.
        if (_renderingReport)
        {
            return;
        }

        DiagnosticInvestigationReport report = _currentReport;
        if (ReferenceEquals(ProductionRules.Model.Report, report))
        {
            report = report with { ProductionRules = ProductionRules.Model.Result };
        }

        BaselineComparisonResult? baseline = Baseline.Model.Result is { } result && result.TargetSessionId == report.SessionId ? result : null;
        string[] replayable = [.. _allSensorRows.Where(ReplayMonitor.IsReplayable).Select(static r => r.SignalId).Distinct(StringComparer.Ordinal)];
        SystemMap.Model.Load(report, baseline, _car, replayable);
        Wiki.Model.Load(report, baseline, _car, replayable);
    }

    private void OpenWikiTopic(string topicId)
    {
        Wiki.Model.Open(topicId);
        MainTabs.SelectedItem = WikiTab;
    }

    private void PlotInReplay(IReadOnlyList<string> signalIds)
    {
        if (IsAnyMonitorRecording)
        {
            FooterStatusText.Text = "Stop the active recording before plotting an earlier one in Replay.";
            return;
        }

        SetMonitorMode(simulator: false);
        int pinned = Monitor.PinSignals(signalIds);
        MainTabs.SelectedItem = MonitorTab;
        FooterStatusText.Text = pinned == 0 ? "This recording holds none of these values for Replay."
            : $"Pinned {pinned} value(s) in Replay.";
    }
}
