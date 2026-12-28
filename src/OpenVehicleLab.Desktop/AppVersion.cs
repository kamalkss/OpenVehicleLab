using System.Reflection;

namespace OpenVehicleLab.Desktop;

/// <summary>The version shown in the window title: the installer's date, or the default number, and the short commit.</summary>
internal static class AppVersion
{
    private const int ShortCommit = 7;

    public static string Current { get; } =
        Describe(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    internal static string Describe(string? full)
    {
        if (string.IsNullOrWhiteSpace(full))
        {
            return "unknown";
        }

        string[] parts = full.Split('+', 2);
        return parts.Length == 1 ? full : $"{parts[0]} ({parts[1][..Math.Min(ShortCommit, parts[1].Length)]})";
    }
}
