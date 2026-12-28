namespace OpenVehicleLab.Core.Diagnostics.Baselines;

/// <summary>
/// The condition a reading was taken in. Only readings of the same regime are compared. Engine speed, coolant temperature
/// and vehicle speed must come from the same ECU and clock, at most 2 s from the reading.
/// </summary>
public enum OperatingRegime
{
    /// <summary>
    /// Engine speed 0, before the first start on this clock, and coolant at 35 degC or less. When this ECU never gave the
    /// outside temperature, coolant within 5 degC of the intake temperature also counts.
    /// </summary>
    ColdSoak = 1,

    /// <summary>400 to 1,000 rpm, coolant at 70 degC or more, standing still.</summary>
    WarmIdle = 2,

    /// <summary>2,200 to 2,800 rpm, coolant at 70 degC or more, standing still.</summary>
    SteadyElevatedRpm = 3,

    /// <summary>400 rpm or more in a recording the user marked as one with electrical load. Such a recording has no other regime.</summary>
    LoadedElectrical = 4,
}
