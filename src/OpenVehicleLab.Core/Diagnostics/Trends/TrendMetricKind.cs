namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>What one recording contributes to a trend over months.</summary>
public enum TrendMetricKind
{
    CylinderMisfireTotal,
    CylinderMisfirePeak,
    CatalystMarginPercent,
    FuelTrimBank1Median,
    FuelTrimBank2Median,
    BatteryVoltageMin,
    CoolantWarmupRate,
}
