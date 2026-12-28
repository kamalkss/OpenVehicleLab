using System.Collections.Immutable;
using System.Globalization;

namespace OpenVehicleLab.Core.Diagnostics.Diary;

/// <summary>One timeline of a car: what the person wrote down, and the readings that were saved. Readings are not stored again.</summary>
public sealed class CarDiary
{
    private const string DayFormat = "yyyy-MM-dd";

    private CarDiary(ImmutableArray<DiaryItem> items, FuelUse fuel) => (Items, Fuel) = (items, fuel);

    /// <summary>The newest first. Entries without a date come last.</summary>
    public ImmutableArray<DiaryItem> Items { get; }

    public FuelUse Fuel { get; }

    /// <param name="entries">The stored entries of one car.</param>
    /// <param name="readings">The saved readings of the same car.</param>
    public static CarDiary Build(IReadOnlyList<VehicleHistoryEntry> entries, IReadOnlyList<DiaryReading> readings)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(readings);
        FuelUse fuel = FuelUse.Of(entries);
        var marks = entries.Where(static e => KindOf(e) == DiaryKind.Reading).ToList();
        var found = new List<(DateTime Order, DiaryItem Item)>();
        foreach (DiaryReading reading in readings)
        {
            VehicleHistoryEntry? mark = marks.Find(e => IsSame(e, reading));
            marks.RemoveAll(e => IsSame(e, reading));
            found.Add((reading.Recorded, new DiaryItem(
                $"reading|{reading.Folder}|{reading.SessionId}", DiaryKind.Reading, "Reading", DateOnly.FromDateTime(reading.Recorded),
                InWords(DateOnly.FromDateTime(reading.Recorded)), reading.Name, MarkOf(mark), Codes(mark), mark, reading, null)));
        }

        foreach (VehicleHistoryEntry entry in entries.Where(static e => KindOf(e) != DiaryKind.Reading).Concat(marks))
        {
            DiaryKind kind = KindOf(entry);
            DateOnly? day = DayOf(entry);
            string when = day is { } known ? InWords(known)
                : string.IsNullOrWhiteSpace(entry.UserEventDate) ? "Date not known"
                : entry.UserEventDate.Trim();
            found.Add((day?.ToDateTime(TimeOnly.MaxValue) ?? DateTime.MinValue, new DiaryItem(
                $"entry|{entry.EntryId}", kind, LabelOf(entry), day, when,
                kind == DiaryKind.Reading ? "A recording that is linked to this car" : entry.Title,
                kind == DiaryKind.Reading ? MarkOf(entry) : entry.Notes, Codes(entry), entry, null,
                entry.Fuel is null ? null : fuel[entry.EntryId])));
        }

        return new CarDiary(
            [.. found.OrderByDescending(static f => f.Order).ThenByDescending(static f => f.Item.Entry?.CreatedUtc, StringComparer.Ordinal).Select(static f => f.Item)],
            fuel);
    }

    /// <summary>The readings to compare for a repair: the last one from before that day and the first one from after it, else those of the same day.</summary>
    public RepairReadings Around(DiaryItem repair)
    {
        ArgumentNullException.ThrowIfNull(repair);
        if (repair.Day is not { } day)
        {
            return new RepairReadings(null, null, "This repair has no full date, so the app cannot find the readings around it.");
        }

        DiaryReading[] readings = [.. Items.Select(static i => i.Reading).OfType<DiaryReading>().OrderBy(static r => r.Recorded)];
        DiaryReading[] sameDay = [.. readings.Where(r => DateOnly.FromDateTime(r.Recorded) == day)];
        DiaryReading? before = readings.LastOrDefault(r => DateOnly.FromDateTime(r.Recorded) < day) ?? sameDay.FirstOrDefault();
        DiaryReading? after = readings.FirstOrDefault(r => DateOnly.FromDateTime(r.Recorded) > day) ?? sameDay.LastOrDefault();
        return before is null ? new RepairReadings(null, null, "There is no reading before this repair.")
            : after is null ? new RepairReadings(null, null, "There is no reading after this repair.")
            : before == after ? new RepairReadings(null, null, "There is only one reading on the day of this repair, so it is not clear if it was before or after.")
            : new RepairReadings(before, after, null);
    }

    public static string InWords(DateOnly day) => day.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    /// <summary>A day in the form that is stored.</summary>
    public static string ForStorage(DateOnly day) => day.ToString(DayFormat, CultureInfo.InvariantCulture);

    /// <summary>The day of an entry: what the person typed, else when the recording was made.</summary>
    internal static DateOnly? DayOf(VehicleHistoryEntry entry) =>
        DateOnly.TryParseExact(entry.UserEventDate?.Trim(), DayFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day
        : string.IsNullOrWhiteSpace(entry.UserEventDate) && DateTime.TryParseExact(
            entry.RecordedTimestampUtc, "yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTime recorded)
            ? DateOnly.FromDateTime(recorded)
            : null;

    private static DiaryKind KindOf(VehicleHistoryEntry entry) => entry.EntryKind switch
    {
        VehicleHistoryEntryKind.DiagnosticRecording or VehicleHistoryEntryKind.ImportedRecording or VehicleHistoryEntryKind.ReferenceRecording => DiaryKind.Reading,
        VehicleHistoryEntryKind.FuelFillUp => DiaryKind.Fuel,
        VehicleHistoryEntryKind.RepairEvent or VehicleHistoryEntryKind.MaintenanceEvent => DiaryKind.Repair,
        VehicleHistoryEntryKind.Symptom or VehicleHistoryEntryKind.FaultObservation => DiaryKind.Symptom,
        _ => DiaryKind.Note,
    };

    private static string LabelOf(VehicleHistoryEntry entry) => entry.EntryKind switch
    {
        VehicleHistoryEntryKind.MaintenanceEvent => "Service",
        VehicleHistoryEntryKind.FaultObservation => "Fault",
        VehicleHistoryEntryKind.ImportedRecording => "Imported file",
        _ => KindOf(entry).ToString(),
    };

    private static ImmutableArray<string> Codes(VehicleHistoryEntry? entry) => entry is null || entry.AssociatedDtcs.IsDefault ? [] : entry.AssociatedDtcs;

    private static string MarkOf(VehicleHistoryEntry? mark) => mark?.IsUserDesignatedHealthy == true ? "You marked the car as healthy in this reading." : string.Empty;

    private static bool IsSame(VehicleHistoryEntry entry, DiaryReading reading) =>
        entry.SessionId == reading.SessionId && entry.WorkspaceRoot is { } folder
        && string.Equals(folder.TrimEnd('\\', '/'), reading.Folder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
