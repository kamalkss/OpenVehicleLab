namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Bounded resource limits for untrusted CSV diagnostic recording imports.</summary>
public static class CsvImportLimits
{
    public const long MaxFileBytes = 32L * 1024L * 1024L;
    public const int MaxDataRows = 100_000;
    public const int MaxColumns = 128;
    public const int MaxFieldChars = 1_024;
    public const int MaxPreviewRows = 25;
}
