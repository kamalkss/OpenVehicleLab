namespace OpenVehicleLab.Core.Export;

/// <summary>Saves a case archive as a file: the whole archive or nothing.</summary>
public static class CaseArchiveFileWriter
{
    /// <returns>The SHA-256 of the manifest.</returns>
    /// <exception cref="InvalidOperationException">An entry may not be archived. No file is written.</exception>
    public static string Write(string path, CaseArchive archive, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(archive);

        // Built in memory first, so that a refused entry never leaves a file behind.
        using var buffer = new MemoryStream();
        string manifest = CaseArchiveWriter.Write(buffer, archive);
        string target = Path.GetFullPath(path);
        string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staging, buffer.ToArray());
            File.Move(staging, target, overwrite);
        }
        finally
        {
            File.Delete(staging);
        }

        return manifest;
    }
}
