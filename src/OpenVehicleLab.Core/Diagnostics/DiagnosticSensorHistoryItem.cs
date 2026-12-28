namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Individual persisted/decoded measurement history row for one selected sensor.</summary>
public sealed record DiagnosticSensorHistoryItem(
    long? AppendIndex,
    int? ClockSegmentId,
    string RelativeTimeDisplay,
    long? TimestampTicks,
    string ValueDisplay,
    string Unit,
    string ValidityDisplay,
    string QueryOutcomeDisplay,
    string RawHex,
    string EcuVerificationDisplay,
    string FailureReason);
