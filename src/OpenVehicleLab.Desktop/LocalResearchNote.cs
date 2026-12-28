namespace OpenVehicleLab.Desktop;

/// <summary>User-saved local research note kept strictly separate from reviewed diagnostic knowledge.</summary>
public sealed record LocalResearchNote(
    string Id,
    string SavedUtc,
    string? TargetDtc,
    string VehicleContext,
    string? SessionId,
    string SourceTitle,
    string SourceUrl,
    string FindingSummary,
    string Notes,
    string TrustClassification = "UserResearchNote_UnreviewedPersonalNote");
