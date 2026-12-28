namespace OpenVehicleLab.Desktop;

/// <summary>Read-only detail of one committed raw CAN record, as text. AppendIndex is the original, never renumbered position.</summary>
public sealed record CanFrameDetail(
    string SessionId,
    string Segment,
    long AppendIndex,
    string Ticks,
    string SourceSequence,
    string Format,
    string RawEnvelopeHex,
    string Validity);
