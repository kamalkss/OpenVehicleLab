namespace OpenVehicleLab.Desktop.Can;

/// <summary>One row of the by-ID view. Standard 0x100 and extended 0x100 are different rows, and so are two buses.</summary>
public readonly record struct CanIdKey(ushort BusId, uint CanId, bool IsExtended);
