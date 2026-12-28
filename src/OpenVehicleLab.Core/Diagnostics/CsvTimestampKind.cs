namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Honest timestamp semantics for imported CSV rows.</summary>
public enum CsvTimestampKind : byte
{
    RelativeSeconds = 0,
    DeviceOrWallClockUnspecifiedTimezone = 1,
    MissingTime = 2,
}
