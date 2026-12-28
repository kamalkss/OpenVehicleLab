using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Versioned local vehicle history entry keeping recording timestamps separate from user-entered event dates
/// and preserving explicit provenance and reference-validation tiers without modifying SQLite evidence.
/// </summary>
/// <param name="IsUserDesignatedHealthy">
/// Set only when the user marked this recording as made while the car was healthy. A reference category alone does not say
/// that. Files written before this field existed read as not marked.
/// </param>
/// <param name="Odometer">Null when it was not written down. Older files do not have it.</param>
/// <param name="Fuel">Only for a fill-up.</param>
public sealed record VehicleHistoryEntry(
    string EntryId,
    string FormatVersion,
    string VehicleProfileId,
    string VehicleSummary,
    VehicleHistoryEntryKind EntryKind,
    string EntrySource,
    string? RecordedTimestampUtc,
    string? UserEventDate,
    string Title,
    string Notes,
    string? SessionId,
    string? WorkspaceRoot,
    string? EvidenceDigest,
    ReferenceRecordingCategory ReferenceCategory,
    ReferenceValidationTier ReferenceTier,
    string? OperatingConditions,
    ImmutableArray<string> AssociatedDtcs,
    string CreatedUtc,
    bool IsUserDesignatedHealthy = false,
    Odometer? Odometer = null,
    FuelFillUp? Fuel = null,
    string? GarageSlotId = null)
{
    public const string SupportedFormatVersion = "ovl.vehicle-history.v1";
}
