namespace OpenVehicleLab.Cli.Commands;

internal static class CliFailure
{
    /// <summary>
    /// The exit code of an error while reading a recording or writing a file. Only the kind of error is printed: its
    /// message can name folders, and this output is meant to be passed on.
    /// </summary>
    public static int Report(Exception exception, TextWriter error)
    {
        (int code, string words) = exception switch
        {
            FileNotFoundException or DirectoryNotFoundException => (ExitCodes.SessionNotFound, "A file or recording was not found."),
            ArgumentException => (ExitCodes.InvalidUsage, "A workspace, recording name or path is not valid."),
            InvalidDataException or IOException or UnauthorizedAccessException => (ExitCodes.StorageError, "A file could not be read or written."),
            _ => (ExitCodes.UnexpectedError, $"It failed ({exception.GetType().Name})."),
        };
        error.WriteLine(words);
        return code;
    }
}
