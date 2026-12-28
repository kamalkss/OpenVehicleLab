using System.Collections.Immutable;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics.Trends;

/// <summary>The trends of one car, one car label and one origin of data.</summary>
public sealed record VehicleTrendReport(
    string VehicleProfileId,
    string? GarageSlotId,
    EvidenceOrigin Origin,
    int SessionCount,
    ImmutableArray<TrendSeries> Series,
    ImmutableArray<TrendRepairMarker> RepairMarkers,
    string ExcludedSessionsNote);
