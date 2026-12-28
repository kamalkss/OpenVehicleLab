namespace OpenVehicleLab.Desktop;

/// <summary>Display projection for one persisted raw diagnostic response envelope preserving ECU verification.</summary>
public sealed record RawEvidenceRow(
    long? RawAppendIndex,
    string AppendIndex,
    string ClockSegmentId,
    string TimestampTicks,
    string SourceSequence,
    string SourceEcu,
    string EcuVerification,
    string ServiceHex,
    string PayloadKind,
    string RawHex,
    string Note);
