using System.Collections.Immutable;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Associates an observed Service 02 freeze-frame snapshot with an explicit FreezeDTC (PID 02) when reported.</summary>
public sealed record DiagnosticFreezeFrameAssociation(
    string? SourceEcu,
    byte FrameNumber,
    ParsedDiagnosticTroubleCode? TriggeringDtc,
    ImmutableArray<DecodedDiagnosticMeasurement> Measurements,
    DiagnosticEvidenceReference? FreezeDtcEvidenceReference);
