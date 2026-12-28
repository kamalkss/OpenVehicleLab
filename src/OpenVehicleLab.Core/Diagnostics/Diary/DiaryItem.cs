using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>One line of the diary.</summary>
/// <param name="Day">Null when the date is not known to the day.</param>
/// <param name="When">The date for people.</param>
/// <param name="Entry">What is stored. Null for a reading without any mark.</param>
/// <param name="Reading">The recording, when it was found.</param>
/// <param name="FuelUse">Only for a fill-up.</param>
public sealed record DiaryItem(
    string Key,
    DiaryKind Kind,
    string Label,
    DateOnly? Day,
    string When,
    string Title,
    string Notes,
    ImmutableArray<string> Codes,
    VehicleHistoryEntry? Entry,
    DiaryReading? Reading,
    FuelResult? FuelUse)
{
    /// <summary>The person wrote it, so the person may change or delete it.</summary>
    public bool IsYours => Kind != DiaryKind.Reading;
}
