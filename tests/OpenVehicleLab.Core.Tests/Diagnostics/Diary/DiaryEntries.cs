using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics.Diary;

/// <summary>Invented diary entries for tests.</summary>
internal static class DiaryEntries
{
    public const string Car = "lexus-is250-2011";

    public static VehicleHistoryEntry Entry(string id, VehicleHistoryEntryKind kind, string? date, string title = "Title", string notes = "") => new(
        id, VehicleHistoryEntry.SupportedFormatVersion, Car, "Car", kind, "User Entry (unverified)", null, date, title, notes, null, null, null,
        ReferenceRecordingCategory.None, ReferenceValidationTier.UserDesignated, null, [], "2026-01-01 00:00:00 UTC");

    /// <summary>A fill-up on a day of January, with the mileage in kilometres.</summary>
    public static VehicleHistoryEntry Fuel(int day, decimal? kilometres, decimal litres, bool full = true, bool missed = false) =>
        Entry("fuel-" + day.ToString(CultureInfo.InvariantCulture), VehicleHistoryEntryKind.FuelFillUp, string.Create(CultureInfo.InvariantCulture, $"2026-01-{day:00}")) with
        {
            Odometer = kilometres is { } value ? new Odometer(value, InMiles: false) : null,
            Fuel = new FuelFillUp(litres, full, missed),
        };
}
