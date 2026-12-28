using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Core.Tests.Testing;

namespace OpenVehicleLab.Core.Tests;

internal static class TestPaths
{
    public static string FindRepositoryRoot()
    {
        string? configured = GetMetadata("OpenVehicleLab.RepositoryRoot");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            string full = Path.GetFullPath(configured);
            if (File.Exists(Path.Combine(full, "OpenVehicleLab.slnx")))
            {
                return full;
            }
        }

        throw new DirectoryNotFoundException(
            "Could not locate repository root containing OpenVehicleLab.slnx."
        );
    }

    public static string FindBuiltCliAssembly()
    {
        string? configured = GetMetadata("OpenVehicleLab.CliAssemblyPath");
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "Assembly metadata 'OpenVehicleLab.CliAssemblyPath' is missing."
            );
        }

        string candidate = Path.GetFullPath(configured);
        if (File.Exists(candidate))
        {
            return candidate;
        }

        throw new FileNotFoundException(
            $"Built CLI assembly not found at '{candidate}'. Ensure OpenVehicleLab.Cli built for the active configuration."
        );
    }

    public static string GetBuildConfiguration() =>
        GetMetadata("OpenVehicleLab.BuildConfiguration") ?? "Release";

    private static string? GetMetadata(string key) =>
        typeof(TestPaths)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.Ordinal))
            ?.Value;
}
