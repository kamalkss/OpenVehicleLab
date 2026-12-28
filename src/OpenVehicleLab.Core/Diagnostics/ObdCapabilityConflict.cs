namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Records conflicting capability evidence (for example, a positive PID response marked unsupported in a bitmap).</summary>
public sealed record ObdCapabilityConflict(
    string SourceEcu,
    byte ServiceId,
    byte ParameterId,
    string Description,
    DiagnosticEvidenceReference? BitmapEvidence,
    DiagnosticEvidenceReference? ContradictingEvidence);
