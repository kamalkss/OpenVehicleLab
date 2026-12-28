using System.Windows.Automation.Peers;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>Exposes the chart to screen readers; its name carries the summary or the inspected sample.</summary>
internal sealed class TelemetryChartAutomationPeer(TelemetryChartControl owner) : FrameworkElementAutomationPeer(owner)
{
    protected override string GetClassNameCore() => nameof(TelemetryChartControl);

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Custom;
}
