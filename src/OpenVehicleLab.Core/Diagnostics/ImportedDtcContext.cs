namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Structured context attached by a user to pasted/imported fault codes without claiming verified ECU origin.</summary>
public sealed record ImportedDtcContext(
    string Code,
    string? ReportingEcu,
    DtcStatusCategory ReportedStatus,
    string? ScanToolSource,
    string? Description,
    string? FreezeFrameNote,
    string? UserNotes);
