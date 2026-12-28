namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Links a decoded measurement, DTC, or finding back to its persisted SQLite observation or manual input.
/// Never invents AppendIndex or ClockSegmentId for unrecorded manual/fixture inputs.
/// </summary>
public sealed record DiagnosticEvidenceReference(
    string? SessionId,
    long? AppendIndex,
    int? ClockSegmentId,
    long? TimestampTicks,
    long? SourceSequence,
    string? SourceEcu,
    string RawHex,
    bool IsManualInput)
{
    public bool IsPersisted => !IsManualInput && AppendIndex.HasValue && !string.IsNullOrWhiteSpace(SessionId);
}
