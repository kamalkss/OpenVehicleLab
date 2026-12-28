namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Distinguishes narrowband O2 voltage+trim from wideband equivalence-ratio+voltage/current PIDs.</summary>
public enum ObdOxygenSensorKind : byte
{
    NarrowbandVoltageAndTrim = 0,
    WidebandEquivalenceRatioAndVoltage = 1,
    WidebandEquivalenceRatioAndCurrent = 2,
}
