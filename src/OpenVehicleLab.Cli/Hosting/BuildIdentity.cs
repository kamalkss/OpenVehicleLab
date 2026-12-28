using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace OpenVehicleLab.Cli.Hosting;

/// <summary>
/// Identity of the running build for grant binding. The authorization logic lives in <c>OpenVehicleLab.Core</c>, so a
/// change there must change the id even when the CLI module itself is byte-identical. The id therefore covers every
/// OpenVehicleLab assembly reachable from the CLI.
/// </summary>
internal static class BuildIdentity
{
    private const string AssemblyPrefix = "OpenVehicleLab.";

    /// <summary>SHA-256 over the sorted assembly names and module version ids, as 64 lowercase hex characters.</summary>
    public static string Compute(IEnumerable<KeyValuePair<string, Guid>> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        string[] lines = [.. assemblies
            .Select(a => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{a.Key}={a.Value:N}"))
            .Order(StringComparer.Ordinal)];
        if (lines.Length == 0)
        {
            throw new ArgumentException("A build id needs at least one assembly.", nameof(assemblies));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))));
    }

    /// <summary>
    /// The root assembly plus every OpenVehicleLab assembly it references, directly or indirectly, with the module version
    /// id of each. Walking references (rather than the assemblies loaded so far) keeps the result independent of load order.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, Guid>> CollectInputs(Assembly root)
    {
        ArgumentNullException.ThrowIfNull(root);
        var found = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>();
        pending.Enqueue(root);
        while (pending.Count > 0)
        {
            Assembly assembly = pending.Dequeue();
            string name = assembly.GetName().Name ?? throw new InvalidOperationException("An assembly has no name.");
            if (!found.TryAdd(name, assembly.ManifestModule.ModuleVersionId))
            {
                continue;
            }

            foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is { } referenced && referenced.StartsWith(AssemblyPrefix, StringComparison.Ordinal) && !found.ContainsKey(referenced))
                {
                    pending.Enqueue(Assembly.Load(reference));
                }
            }
        }

        return [.. found.OrderBy(kv => kv.Key, StringComparer.Ordinal)];
    }
}
