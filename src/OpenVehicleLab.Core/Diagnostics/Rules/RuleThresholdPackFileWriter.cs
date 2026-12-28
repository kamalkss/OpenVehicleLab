namespace OpenVehicleLab.Core.Diagnostics.Rules;

/// <summary>Saves a limits.json: the whole file or nothing. A failed save leaves the old file as it was.</summary>
public static class RuleThresholdPackFileWriter
{
    /// <exception cref="InvalidOperationException">The limits are not valid. No file is touched.</exception>
    public static void Write(string path, RuleThresholdPack pack)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = RuleThresholdPackWriter.Write(pack);
        string target = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        string staging = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staging, json);
            File.Move(staging, target, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }
}
