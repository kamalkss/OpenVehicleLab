namespace OpenVehicleLab.Cli.Commands;

/// <summary>"--name value" pairs of one command, each allowed once.</summary>
internal static class CliOptionSet
{
    /// <returns>False after saying on <paramref name="error"/> what is wrong.</returns>
    public static bool TryRead(
        string[] args, int start, IReadOnlyCollection<string> required, IReadOnlyCollection<string> optional,
        TextWriter error, out Dictionary<string, string> values)
    {
        values = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = start; i < args.Length; i++)
        {
            string name = args[i];
            if (!required.Contains(name) && !optional.Contains(name))
            {
                error.WriteLine($"Unknown argument '{name}'.");
                return false;
            }

            if (!CliArguments.TryReadValue(args, ref i, name, error, out string value))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(value) || !values.TryAdd(name, value))
            {
                error.WriteLine($"'{name}' needs one value, given once.");
                return false;
            }
        }

        foreach (string name in required)
        {
            if (!values.ContainsKey(name))
            {
                error.WriteLine($"Missing required '{name}' option.");
                return false;
            }
        }

        return true;
    }
}
