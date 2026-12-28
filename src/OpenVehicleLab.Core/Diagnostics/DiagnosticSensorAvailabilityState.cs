namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Explicit diagnostic sensor availability states for UI and reporting.</summary>
public enum DiagnosticSensorAvailabilityState : byte
{
    Unknown = 0,
    SupportedDecoded = 1,
    SupportedUndecoded = 2,
    Unsupported = 3,
    Unavailable = 4,
    EnhancedRequired = 5,
    ExternalMeasurementRequired = 6,
    SupportedNotMeasured = 7,
}
