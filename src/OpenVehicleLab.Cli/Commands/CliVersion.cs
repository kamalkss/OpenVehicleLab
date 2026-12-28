using System.Reflection;

namespace OpenVehicleLab.Cli.Commands;

internal static class CliVersion
{
    /// <summary>The build's version number without the commit behind "+".</summary>
    public static string Current { get; } =
        typeof(CliVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "unknown";
}
