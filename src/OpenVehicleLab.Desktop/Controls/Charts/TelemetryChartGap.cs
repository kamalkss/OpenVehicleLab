namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>A declared acquisition loss, bounded by the recorded samples on either side of it.</summary>
internal readonly record struct TelemetryChartGap(double Time, double Start, double End);
