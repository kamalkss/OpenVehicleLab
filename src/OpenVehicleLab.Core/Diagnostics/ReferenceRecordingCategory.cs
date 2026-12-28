namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Operating-condition / comparison category for a designated reference recording.</summary>
public enum ReferenceRecordingCategory
{
    None = 0,
    ColdStart = 1,
    WarmIdle = 2,
    ControlledStationary = 3,
    BatteryAndCharging = 4,
    BeforeRepair = 5,
    AfterRepair = 6,
    GeneralReference = 7,
}
