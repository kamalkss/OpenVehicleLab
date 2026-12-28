namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Supported external diagnostic CSV recording layouts.</summary>
public enum CsvFormatKind : byte
{
    GenericWide = 0,
    CarScannerLong = 1,
}
