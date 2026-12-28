namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>
/// One wheel speed decoded from a recorded broadcast. Nothing in this project creates one yet: it is the input that rule R14
/// waits for.
/// </summary>
/// <param name="SourceName">The module that sent it, such as "ABS". The four wheels must share it.</param>
/// <param name="EvidenceLevel">How far the meaning was checked. Only 3 (cross-checked) is used.</param>
public sealed record WheelSpeedSample(
    WheelPosition Wheel,
    decimal KilometresPerHour,
    string SourceName,
    int ClockSegmentId,
    long TimestampTicks,
    int EvidenceLevel,
    DiagnosticEvidenceReference EvidenceReference);
