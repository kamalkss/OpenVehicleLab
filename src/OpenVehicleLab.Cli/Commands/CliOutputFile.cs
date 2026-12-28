using System.Text;

namespace OpenVehicleLab.Cli.Commands;

internal static class CliOutputFile
{
    /// <summary>False, after saying so, when the file exists: a command never replaces one.</summary>
    public static bool IsFree(string path, TextWriter error)
    {
        if (!File.Exists(path))
        {
            return true;
        }

        error.WriteLine("The output file exists already. It was not changed.");
        return false;
    }

    public static void Write(string path, string text)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(text);
    }
}
