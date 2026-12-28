namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Category of a local vehicle history timeline event.</summary>
public enum VehicleHistoryEntryKind
{
    DiagnosticRecording = 0,
    ImportedRecording = 1,
    FaultObservation = 2,
    Investigation = 3,
    MaintenanceEvent = 4,
    RepairEvent = 5,
    UserNote = 6,
    ReferenceRecording = 7,
    FuelFillUp = 8,
    Symptom = 9,
}
