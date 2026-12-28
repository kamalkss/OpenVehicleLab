using OpenVehicleLab.Core.Diagnostics.CarFiles;

namespace OpenVehicleLab.Core.Diagnostics.Import;

/// <summary>A signalset file of the person. It is read only up to the size limit, and no folder is named in an error.</summary>
public static class ObdbSignalsetFile
{
    public static ObdbImportResult Import(string path, ObdbImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return BoundedJsonText.Read(path, ObdbSignalsetImporter.MaxJsonBytes, out string? error) is { } json
            ? ObdbSignalsetImporter.Import(json, options)
            : new ObdbImportResult(null, [], [error!]);
    }
}
