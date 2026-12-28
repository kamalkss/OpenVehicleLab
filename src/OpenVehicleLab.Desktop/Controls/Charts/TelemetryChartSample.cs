using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Desktop.Controls.Charts;

/// <summary>One recorded sample that can be inspected. <see cref="Point"/> is the projection's own instance.</summary>
internal sealed record TelemetryChartSample(int SeriesIndex, string SignalId, SignalChartPoint Point, bool IsValid)
{
    /// <summary>Null for an invalid or missing sample, whose <c>Point.Value</c> is only a placeholder.</summary>
    public double? Value => IsValid ? Point.Value : null;
}
