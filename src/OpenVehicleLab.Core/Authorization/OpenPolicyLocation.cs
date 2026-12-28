namespace OpenVehicleLab.Core.Authorization;

/// <summary>Where the local authorization file lives. It is a per-user file outside Git. Only the Allow button of the car build writes it (ADR 0005).</summary>
public static class OpenPolicyLocation
{
    public const string FileName = "open-authorization.v1.json";

    public static string DefaultPath() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "OpenVehicleLab",
        FileName);

    /// <summary>True when the file sits inside a Git working tree, where it could be committed or shared by accident.</summary>
    public static bool IsInsideGitWorkingTree(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? directory = Path.GetDirectoryName(Path.GetFullPath(path));
        while (directory is not null)
        {
            string marker = Path.Combine(directory, ".git");
            if (Directory.Exists(marker) || File.Exists(marker))
            {
                return true;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return false;
    }
}
