namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Grouped sensor overview row summarizing availability, latest recorded reading, count, and min/max without mixing ECUs or freeze-frames.</summary>
public sealed record DiagnosticSensorCatalogRow(
    string SignalId,
    string DisplayName,
    string VehicleSystem,
    DiagnosticEntityKind EntityKind,
    string SourceEcu,
    byte ServiceId,
    byte? ParameterId,
    byte? FrameNumber,
    string ServiceDisplay,
    string ParameterDisplay,
    string ValueDisplay,
    string LatestTimestampDisplay,
    int ObservationCount,
    string MinValueDisplay,
    string MaxValueDisplay,
    string Unit,
    DiagnosticSensorAvailabilityState AvailabilityState,
    string AvailabilityDisplay,
    string ValidityDisplay,
    string EcuVerificationDisplay,
    string RawHex,
    string RelatedDtcs,
    string RelatedFindings,
    long? LatestAppendIndex,
    long? TimestampTicks,
    int? ClockSegmentId,
    bool IsAnonymousEcu = false)
{
    public override string ToString() => $"{DisplayName} ({SourceEcu}) [{Unit}]";
}
