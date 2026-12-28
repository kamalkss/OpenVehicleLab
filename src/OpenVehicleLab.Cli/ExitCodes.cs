namespace OpenVehicleLab.Cli;

internal static class ExitCodes
{
    public const int Success = 0;
    public const int InvalidUsage = 2;
    public const int RecordingFailed = 3;
    public const int SessionNotFound = 4;
    public const int IncompleteSession = 5;
    public const int StorageError = 6;
    public const int NonTerminalSession = 7;
    public const int DestinationConflict = 8;
    public const int ExportFailed = 9;
    public const int UnexpectedError = 10;

    /// <summary>A check of a file or a definition did not pass.</summary>
    public const int VerificationFailed = 11;
}
