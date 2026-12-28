using System.Reflection;
using System.Text.Json;
using OpenVehicleLab.Core.Tests.Testing;

namespace OpenVehicleLab.Core.Tests.Architecture;

internal static class CoreDependencyGuard
{
    // Deliberate allowlist of portable BCL runtime assemblies needed by Core (OVL-002..005).
    // Does not permit System.* indiscriminately (e.g. System.IO.Ports, System.Net.Http, WPF/WinForms are rejected).
    private static readonly HashSet<string> AllowedCompiledAssemblies = new(
        StringComparer.OrdinalIgnoreCase
    )
    {
        "System.Runtime",
        "System.Collections",
        "System.Collections.Immutable",
        "System.Linq",
        "System.Memory",
        "System.Buffers",
        "System.Text.Encoding",
        "System.Text.Encoding.Extensions", // Strict UTF8Encoding for OVL-CANON-1
        "System.Text.Json",
        "System.Security.Cryptography",
        "System.Threading",
        "System.Threading.Channels",
        "System.Threading.Tasks",
        "System.Numerics.Vectors",
        "netstandard",
        "System.IO.Compression", // In-memory zip for case archives (ovl.case-archive.v1); opens no file by itself
    };
    private static readonly string[] InspectedItemTypes =
    [
        "ProjectReference",
        "PackageReference",
        "FrameworkReference",
        "Reference",
    ];

    public static async Task<IReadOnlyList<string>> ValidateEvaluatedProjectAsync(
        string projectPath,
        string? configuration = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        if (!File.Exists(projectPath))
        {
            return [$"Project file not found: '{projectPath}'."];
        }

        var args = new List<string>
        {
            "msbuild",
            projectPath,
            "-nologo",
            "-getItem:ProjectReference",
            "-getItem:PackageReference",
            "-getItem:FrameworkReference",
            "-getItem:Reference",
        };
        if (!string.IsNullOrWhiteSpace(configuration))
        {
            args.Add($"-p:Configuration={configuration}");
        }

        ProcessRunResult run = await TestProcessRunner
            .RunAsync(
                "dotnet",
                args,
                TimeSpan.FromSeconds(30),
                cancellationToken: cancellationToken
            )
            .ConfigureAwait(false);
        if (run.Outcome != ProcessRunOutcome.Exited || run.ExitCode != 0)
        {
            return
            [
                $"Failed to evaluate MSBuild items for '{projectPath}' (Outcome={run.Outcome}, ExitCode={run.ExitCode}): {run.StdErr}",
            ];
        }

        return ValidateEvaluatedItemsJson(run.StdOut);
    }

    public static IReadOnlyList<string> ValidateEvaluatedItemsJson(string msbuildJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(msbuildJson);
        var violations = new List<string>();
        using JsonDocument doc = JsonDocument.Parse(msbuildJson);
        if (!doc.RootElement.TryGetProperty("Items", out JsonElement itemsRoot))
        {
            return ["MSBuild evaluation JSON is missing 'Items' root property."];
        }

        foreach (string itemType in InspectedItemTypes)
        {
            if (
                !itemsRoot.TryGetProperty(itemType, out JsonElement itemArray)
                || itemArray.ValueKind != JsonValueKind.Array
            )
            {
                continue;
            }

            foreach (JsonElement item in itemArray.EnumerateArray())
            {
                string identity = item.TryGetProperty("Identity", out JsonElement idProp)
                    ? idProp.GetString() ?? "<unknown>"
                    : "<unknown>";
                // Ignore implicit SDK-generated Microsoft.NETCore.App FrameworkReference
                if (
                    string.Equals(itemType, "FrameworkReference", StringComparison.Ordinal)
                    && string.Equals(
                        identity,
                        "Microsoft.NETCore.App",
                        StringComparison.OrdinalIgnoreCase
                    )
                )
                {
                    continue;
                }

                violations.Add($"Prohibited evaluated {itemType} in Core: '{identity}'.");
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> ValidateLockFileJson(string lockFileJson)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockFileJson);
        var violations = new List<string>();
        using JsonDocument doc = JsonDocument.Parse(lockFileJson);
        if (!doc.RootElement.TryGetProperty("dependencies", out JsonElement depsRoot))
        {
            return ["Lockfile JSON is missing 'dependencies' property."];
        }

        foreach (JsonProperty tfm in depsRoot.EnumerateObject())
        {
            foreach (JsonProperty dep in tfm.Value.EnumerateObject())
            {
                violations.Add(
                    $"Prohibited lockfile dependency in Core ({tfm.Name}): '{dep.Name}'."
                );
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> ValidateCompiledReferences(
        IEnumerable<string> referencedAssemblyNames
    )
    {
        ArgumentNullException.ThrowIfNull(referencedAssemblyNames);
        var violations = new List<string>();
        foreach (string name in referencedAssemblyNames)
        {
            if (!AllowedCompiledAssemblies.Contains(name))
            {
                violations.Add($"Prohibited compiled assembly reference in Core: '{name}'.");
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> ValidateAssembly(System.Reflection.Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        IEnumerable<string> names = assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(n => n!);
        return ValidateCompiledReferences(names);
    }
}
