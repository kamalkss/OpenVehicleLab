namespace OpenVehicleLab.Cli.Commands;

internal static class CliArguments
{
    public static bool IsHelpFlag(string arg) =>
        string.Equals(arg, "--help", StringComparison.Ordinal) ||
        string.Equals(arg, "-h", StringComparison.Ordinal);

    public static bool TryReadValue(string[] args, ref int index, string optionName, TextWriter error, out string value)
    {
        if (index + 1 >= args.Length)
        {
            error.WriteLine($"Missing value for '{optionName}'.");
            value = string.Empty;
            return false;
        }

        value = args[++index];
        return true;
    }
}
