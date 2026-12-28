namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>A repair or maintenance of the Diary, on the day the person gave.</summary>
public sealed record TrendRepairMarker(DateTimeOffset DateUtc, string Label, VehicleHistoryEntryKind Kind);
