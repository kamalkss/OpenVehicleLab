namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>The sample now inspected, or null when inspection was cleared.</summary>
internal sealed class ChartInspectionChangedEventArgs(TelemetryChartSample? sample) : EventArgs
{
    public TelemetryChartSample? Sample { get; } = sample;
}
