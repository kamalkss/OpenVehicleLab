namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Defines whether a diagnostic trouble code is standardized or manufacturer/protocol specific.</summary>
public enum DtcNamespace : byte
{
    Unknown = 0,
    SaeJ2012Standard = 1,
    ManufacturerSpecific = 2,
    RawProtocolSpecific = 3,
    Reserved = 4,
}
