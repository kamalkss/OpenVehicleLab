using System.Collections.Immutable;
using System.Globalization;
using OpenVehicleLab.Core.Evidence;

namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>Decides which recordings may form the baseline. Every recording left out keeps its place and its reason.</summary>
internal sealed class BaselineSelection
{
    private readonly SortedDictionary<int, ExcludedBaselineSession> _excluded = [];

    public BaselineSelection(BaselineSessionSnapshot target, ImmutableArray<BaselineSessionSnapshot> candidates, ImmutableArray<VehicleHistoryEntry> history)
    {
        var healthy = new List<(int Position, BaselineSessionSnapshot Session)>();
        for (int position = 0; position < candidates.Length; position++)
        {
            BaselineSessionSnapshot candidate = candidates[position];
            if (IsSameRecording(candidate, target))
            {
                Exclude(position, candidate, ExcludedSessionReason.SameRecording, "this is the recording being judged");
            }
            else if (!candidate.IsUserDesignatedHealthy)
            {
                Exclude(position, candidate, ExcludedSessionReason.NotMarkedHealthy, "you did not mark this recording as healthy");
            }
            else
            {
                healthy.Add((position, candidate));
            }
        }

        // One wrong car or origin means that the list itself is wrong, so nothing is compared.
        if (string.IsNullOrWhiteSpace(target.VehicleKey) || healthy.Any(h => !SameText(h.Session.VehicleKey, target.VehicleKey)))
        {
            Status = BaselineStatus.VehicleMismatch;
            Reason = "The recordings are not all from the same named car.";
            return;
        }

        if (target.EvidenceOrigin is not (EvidenceOrigin.Synthetic or EvidenceOrigin.Physical) || healthy.Any(h => h.Session.EvidenceOrigin != target.EvidenceOrigin))
        {
            Status = BaselineStatus.OriginMismatch;
            Reason = "Real, synthetic and unknown recordings are never compared with each other.";
            return;
        }

        // Without a label on the recording being judged, two labels among the others mean that the car cannot be told.
        bool severalSlots = string.IsNullOrWhiteSpace(target.GarageSlotId)
            && healthy.Select(static h => h.Session.GarageSlotId?.Trim()).Where(static s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1;
        VehicleHistoryEntry[] events = [.. (history.IsDefault ? [] : history).Where(e =>
            e.EntryKind is VehicleHistoryEntryKind.RepairEvent or VehicleHistoryEntryKind.MaintenanceEvent
            && (string.IsNullOrWhiteSpace(e.VehicleProfileId) || SameText(e.VehicleProfileId, target.VehicleKey))
            && !IsOtherSlot(e.GarageSlotId, target.GarageSlotId))];
        HashSet<(string?, byte, string)> calibration = Calibration(target);
        var accepted = new List<BaselineSessionSnapshot>();
        for (int i = 0; i < healthy.Count; i++)
        {
            (int position, BaselineSessionSnapshot candidate) = healthy[i];
            if (string.IsNullOrWhiteSpace(candidate.SessionId) || healthy.Take(i).Any(earlier => IsSameRecording(candidate, earlier.Session)))
            {
                Exclude(position, candidate, ExcludedSessionReason.SameRecording, "it has no id, or it is a second copy of another recording");
            }
            else if (IsOtherSlot(candidate.GarageSlotId, target.GarageSlotId)
                || (severalSlots && !string.IsNullOrWhiteSpace(candidate.GarageSlotId)))
            {
                Exclude(position, candidate, ExcludedSessionReason.OtherGarageSlot, severalSlots
                    ? "the other recordings have different garage slots and this one has none, so the car cannot be told"
                    : "it belongs to another garage slot, so another car");
            }
            else if (candidate.RecordedUtc >= target.RecordedUtc)
            {
                Exclude(position, candidate, ExcludedSessionReason.NotEarlierThanTarget, "it was not made before the recording being judged");
            }
            else if (candidate.Report.IsPartialAnalysis)
            {
                Exclude(position, candidate, ExcludedSessionReason.PartialAnalysis, "only part of it could be analysed");
            }
            else if (string.IsNullOrWhiteSpace(target.AdapterFamily) || !SameText(candidate.AdapterFamily, target.AdapterFamily))
            {
                Exclude(position, candidate, ExcludedSessionReason.AdapterChanged, "it used another kind of adapter, or the adapter is not known");
            }
            else if (!calibration.SetEquals(Calibration(candidate)))
            {
                Exclude(position, candidate, ExcludedSessionReason.CalibrationChanged, "the car's software calibration differs, or was read in only one of the two");
            }
            else if (events.FirstOrDefault(e => IsBetween(e, candidate.RecordedUtc, target.RecordedUtc)) is { } repair)
            {
                Exclude(position, candidate, ExcludedSessionReason.RepairOrMaintenance, Day(repair.UserEventDate) is { } day
                    ? $"a repair or maintenance of {day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} came after it, or on the same day"
                    : "a repair or maintenance without a readable date may have come after it; add its date as YYYY-MM-DD");
            }
            else
            {
                accepted.Add(candidate);
            }
        }

        Sessions = [.. accepted];
        IsCalibrationKnown = calibration.Count > 0;
        Status = Sessions.Length < BaselineComparator.MinBaselineSessions ? BaselineStatus.InsufficientSessions : BaselineStatus.Ready;
        string left = string.Join(", ", _excluded.Values.GroupBy(static e => e.Reason).OrderBy(static g => g.Key).Select(static g => $"{Number(g.Count())} {Words(g.Key)}"));
        Reason = $"{Number(Sessions.Length)} usable healthy recordings; {Number(BaselineComparator.MinBaselineSessions)} needed." +
            (left.Length == 0 ? "" : $" Left out: {left}.");
    }

    public BaselineStatus Status { get; }

    public string Reason { get; }

    public ImmutableArray<BaselineSessionSnapshot> Sessions { get; } = [];

    public ImmutableArray<ExcludedBaselineSession> Excluded => [.. _excluded.Values];

    public bool IsCalibrationKnown { get; }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static bool SameText(string? a, string? b) =>
        !string.IsNullOrWhiteSpace(a) && string.Equals(a.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Both labelled, and differently.</summary>
    private static bool IsOtherSlot(string? slot, string? target) =>
        !string.IsNullOrWhiteSpace(slot) && !string.IsNullOrWhiteSpace(target) && !SameText(slot, target);

    private static bool IsSameRecording(BaselineSessionSnapshot a, BaselineSessionSnapshot b) =>
        SameText(a.SessionId, b.SessionId) || SameText(a.Report.EvidenceDigest, b.Report.EvidenceDigest);

    /// <summary>Calibration identifiers and verification numbers. The module name (part 0A) is not a calibration.</summary>
    private static HashSet<(string?, byte, string)> Calibration(BaselineSessionSnapshot session) =>
        [.. (session.CalibrationIds.IsDefault ? [] : session.CalibrationIds)
            .Concat(session.Report.CalibrationIds.IsDefault ? [] : session.Report.CalibrationIds)
            .Where(static c => c.Part is 0x04 or 0x06)
            .Select(static c => (c.SourceEcu?.Trim(), c.Part, c.Value.Trim()))];

    /// <summary>
    /// The history has days, not times, so a recording of the same day may be from before or after the repair. It then counts
    /// as before. An event without a readable date happened at some time up to the day it was written down.
    /// </summary>
    private static bool IsBetween(VehicleHistoryEntry entry, DateTimeOffset baseline, DateTimeOffset target)
    {
        DateOnly? day = Day(entry.UserEventDate);
        DateOnly earliest = day ?? DateOnly.MinValue;
        DateOnly latest = day ?? Day(entry.CreatedUtc) ?? DateOnly.MaxValue;
        return Date(baseline) <= latest && earliest <= Date(target);
    }

    private static DateOnly Date(DateTimeOffset time) => DateOnly.FromDateTime(time.UtcDateTime);

    private static DateOnly? Day(string? text) =>
        text?.Trim() is { Length: >= 10 } date
        && DateOnly.TryParseExact(date[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? day
            : null;

    private static string Words(ExcludedSessionReason reason) => reason switch
    {
        ExcludedSessionReason.NotMarkedHealthy => "not marked healthy",
        ExcludedSessionReason.SameRecording => "the same recording again",
        ExcludedSessionReason.NotEarlierThanTarget => "not made earlier",
        ExcludedSessionReason.AdapterChanged => "with another or unknown adapter",
        ExcludedSessionReason.CalibrationChanged => "with another or unread calibration",
        ExcludedSessionReason.RepairOrMaintenance => "from before a repair or maintenance",
        ExcludedSessionReason.PartialAnalysis => "analysed only in part",
        ExcludedSessionReason.OtherGarageSlot => "of another car's slot",
        _ => throw new InvalidOperationException($"No words exist for '{reason}'."),
    };

    private void Exclude(int position, BaselineSessionSnapshot session, ExcludedSessionReason reason, string detail) =>
        _excluded.Add(position, new(session.SessionId, reason, detail));
}
