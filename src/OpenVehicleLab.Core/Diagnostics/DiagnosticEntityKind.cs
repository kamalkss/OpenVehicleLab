namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Distinguishes physical sensors, ECU-computed signals, network traffic, DTCs, components, and findings.</summary>
public enum DiagnosticEntityKind : byte
{
    PhysicalSensor = 0,
    ActuatorFeedback = 1,
    EcuCalculatedMeasurement = 2,
    EcuState = 3,
    NetworkSignal = 4,
    DiagnosticTroubleCode = 5,
    DerivedMeasurement = 6,
    ExternalInstrumentMeasurement = 7,
    PhysicalComponent = 8,
    DiagnosticFinding = 9,
}
