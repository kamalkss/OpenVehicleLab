using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Desktop.Sessions;

namespace OpenVehicleLab.Desktop.Baselines;

/// <summary>The user's own mark that the car was healthy in a recording. Nothing else ever sets it.</summary>
public static class HealthyDesignation
{
    /// <summary>Without make, model and year two different cars could share one history.</summary>
    public static bool IsCarNamed(VehicleApplicabilityProfile profile) =>
        profile is { Manufacturer: not null, Model: not null, ModelYear: not null };

    public static bool IsMarked(LocalVehicleHistoryStore store, LoadedDiagnosticSession session, string vehicleId)
    {
        ArgumentNullException.ThrowIfNull(store);
        return IsMarked(store.LoadAll(), session, vehicleId);
    }

    public static bool IsMarked(IEnumerable<VehicleHistoryEntry> entries, LoadedDiagnosticSession session, string vehicleId) =>
        Find(entries, session) is { IsUserDesignatedHealthy: true } entry && entry.VehicleProfileId == vehicleId;

    /// <summary>Sets or removes the mark for this car. An entry that exists keeps its notes and reference category.</summary>
    public static VehicleHistoryEntry Set(LocalVehicleHistoryStore store, LoadedDiagnosticSession session, string vehicleId, string vehicleSummary, bool healthy, string? garageSlotId = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(session);
        VehicleHistoryEntry entry = Find(store.LoadAll(), session) ?? new VehicleHistoryEntry(
            SessionReference.CreateHistoryAssociationEntryId(session.WorkspaceRoot, session.SessionId),
            VehicleHistoryEntry.SupportedFormatVersion,
            vehicleId,
            vehicleSummary,
            VehicleHistoryEntryKind.DiagnosticRecording,
            "SQLite Session",
            session.Snapshot?.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture),
            UserEventDate: null,
            $"Session '{session.SessionId}'",
            Notes: string.Empty,
            session.SessionId,
            SessionReference.NormalizeWorkspaceRoot(session.WorkspaceRoot),
            session.Report.EvidenceDigest,
            ReferenceRecordingCategory.None,
            ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            [.. session.Report.ReportedDtcs.Select(static d => d.DisplayCode).Distinct(StringComparer.OrdinalIgnoreCase)],
            CreatedUtc: string.Empty);
        return store.Upsert(entry with { VehicleProfileId = vehicleId, IsUserDesignatedHealthy = healthy, GarageSlotId = garageSlotId });
    }

    private static VehicleHistoryEntry? Find(IEnumerable<VehicleHistoryEntry> entries, LoadedDiagnosticSession session)
    {
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(session);
        string id = SessionReference.CreateHistoryAssociationEntryId(session.WorkspaceRoot, session.SessionId);
        return entries.FirstOrDefault(e => e.EntryId == id);
    }
}
