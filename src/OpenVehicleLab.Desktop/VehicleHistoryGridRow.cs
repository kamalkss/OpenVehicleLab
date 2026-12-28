namespace OpenVehicleLab.Desktop;

/// <summary>Read-only row projecting a local VehicleHistoryEntry for the History &amp; Compare DataGrid.</summary>
public sealed record VehicleHistoryGridRow(
    string EntryId,
    string KindLabel,
    string RecordedUtcDisplay,
    string UserEventDateDisplay,
    string SessionIdDisplay,
    string ReferenceDisplay,
    string Title,
    string OperatingConditionsDisplay,
    string AssociatedDtcsDisplay,
    string EntrySource,
    string? WorkspaceRoot,
    string? SessionId);
