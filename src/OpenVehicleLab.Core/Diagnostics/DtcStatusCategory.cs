namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Protocol-level DTC lifecycle category.</summary>
public enum DtcStatusCategory : byte
{
    Unknown = 0,
    Stored = 1,
    Pending = 2,
    Permanent = 3,
    ManualEntry = 4,
}
