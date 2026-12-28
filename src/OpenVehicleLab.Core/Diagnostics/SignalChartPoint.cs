namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>One timestamped chart coordinate (valid observation or invalid/missing marker).</summary>
public sealed record SignalChartPoint(
    double TimeCoordinate,
    double Value,
    long? AppendIndex,
    long TimestampTicks,
    string Label);
