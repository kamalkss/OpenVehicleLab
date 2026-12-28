using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics.Trends;

namespace OpenVehicleLab.Desktop.Trends;

/// <summary>One pill of the Trends page and the metrics it draws.</summary>
internal sealed record TrendMetricChoice(string Name, ImmutableArray<TrendMetricKind> Metrics)
{
    public static ImmutableArray<TrendMetricChoice> All { get; } =
    [
        new("Misfires", [TrendMetricKind.CylinderMisfireTotal, TrendMetricKind.CylinderMisfirePeak]),
        new("Catalyst margin", [TrendMetricKind.CatalystMarginPercent]),
        new("Fuel trim B1/B2", [TrendMetricKind.FuelTrimBank1Median, TrendMetricKind.FuelTrimBank2Median]),
        new("Battery voltage", [TrendMetricKind.BatteryVoltageMin]),
        new("Warm-up rate", [TrendMetricKind.CoolantWarmupRate]),
    ];
}
