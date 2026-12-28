using System.Collections.Immutable;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Diary;

namespace OpenVehicleLab.Desktop.Diary;

/// <summary>What the person typed for one entry, already checked.</summary>
/// <param name="Changed">The entry that is changed, or null for a new one.</param>
internal sealed record DiaryDraft(
    DiaryKind Kind, VehicleHistoryEntry? Changed, DateOnly? Day, string Title, string Notes, ImmutableArray<string> Codes, Odometer? Odometer, FuelFillUp? Fuel, string? GarageSlotId = null);
