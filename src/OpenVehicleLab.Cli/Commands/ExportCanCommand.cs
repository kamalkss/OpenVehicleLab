using System.Globalization;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Copies the CAN frames of a finished session into SavvyCAN CSV files. It opens no port and changes no session.</summary>
internal static class ExportCanCommand
{
    private const string Usage = "Usage: ovl export-can --workspace <path> --session <id> --output <new folder> [--require-complete]";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine(Usage);
            output.WriteLine();
            output.WriteLine("Writes one CSV file for each recorded clock, and manifest.json with losses and what was left out.");
            return ExitCodes.Success;
        }

        string? workspace = null;
        string? sessionId = null;
        string? destination = null;
        bool requireComplete = false;
        for (int i = 0; i < args.Length; i++)
        {
            bool read;
            switch (args[i])
            {
                case "--workspace":
                    read = CliArguments.TryReadValue(args, ref i, "--workspace", error, out workspace);
                    break;
                case "--session":
                    read = CliArguments.TryReadValue(args, ref i, "--session", error, out sessionId);
                    break;
                case "--output":
                    read = CliArguments.TryReadValue(args, ref i, "--output", error, out destination);
                    break;
                case "--require-complete":
                    read = requireComplete = true;
                    break;
                default:
                    error.WriteLine($"Unknown option '{args[i]}' for 'export-can'.");
                    error.WriteLine("Run 'ovl export-can --help' for usage information.");
                    return ExitCodes.InvalidUsage;
            }

            if (!read)
            {
                return ExitCodes.InvalidUsage;
            }
        }

        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(destination))
        {
            error.WriteLine("The options '--workspace', '--session' and '--output' are required.");
            return ExitCodes.InvalidUsage;
        }

        try
        {
            WorkspacePaths.ValidateSessionId(sessionId);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid session id '{sessionId}': {ex.Message}");
            return ExitCodes.InvalidUsage;
        }

        return ExportAsync(workspace, sessionId, destination, requireComplete, output, error).GetAwaiter().GetResult();
    }

    private static async Task<int> ExportAsync(
        string workspace,
        string sessionId,
        string destination,
        bool requireComplete,
        TextWriter output,
        TextWriter error)
    {
        try
        {
            await using ICommittedEvidenceReader reader = await new SqliteSessionStore(workspace).OpenTerminalSnapshotAsync(sessionId).ConfigureAwait(false);
            if (requireComplete && reader.Header.Completeness != CompletenessStatus.Complete)
            {
                error.WriteLine($"Session '{sessionId}' completeness is '{reader.Header.Completeness}', not 'Complete'.");
                return ExitCodes.IncompleteSession;
            }

            Write(output, sessionId, await SavvyCanCsvExporter.ExportAsync(reader, destination).ConfigureAwait(false));
            return ExitCodes.Success;
        }
        catch (FileNotFoundException ex)
        {
            error.WriteLine($"Session not found: {ex.Message}");
            return ExitCodes.SessionNotFound;
        }
        catch (InvalidOperationException ex)
        {
            error.WriteLine($"Export rejected: {ex.Message}");
            return ExitCodes.NonTerminalSession;
        }
        catch (IOException ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine($"Destination conflict: {ex.Message}");
            return ExitCodes.DestinationConflict;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"CAN export failed: {ex.Message}");
            return ExitCodes.ExportFailed;
        }
    }

    private static void Write(TextWriter output, string sessionId, SavvyCanExportResult result)
    {
        static string N(long number) => number.ToString(CultureInfo.InvariantCulture);
        output.WriteLine("OpenVehicleLab — SavvyCAN CSV Export");
        output.WriteLine();
        output.WriteLine($"Session: {sessionId}");
        output.WriteLine($"Origin: {result.Origin}");
        output.WriteLine($"Output directory: {result.OutputDirectory}");
        output.WriteLine($"Frames: {N(result.FrameCount)}");
        foreach (SavvyCanExportFile file in result.Files)
        {
            output.WriteLine($"  {file.FileName}: {N(file.FrameCount)} frames on clock {N(file.ClockSegmentId)} ({file.ClockKind}){(file.TimesRoundedDown ? ", times rounded down to microseconds" : "")}");
        }

        output.WriteLine($"Left out - remote requests: {N(result.RemoteRequestsLeftOut)}, error frames: {N(result.ErrorFramesLeftOut)}, unreadable records: {N(result.UnreadableRecords)}");
        output.WriteLine($"Recorded losses: {N(result.GapRecordCount)}, known lost records: {N(result.KnownLostCount)} (listed in {SavvyCanCsvExporter.ManifestFileName})");
        output.WriteLine($"Completeness: {result.Completeness}");
        output.WriteLine($"Evidence digest: {result.EvidenceDigest}");
        output.WriteLine("Raw frames of a real car can contain private data such as the VIN. Do not share them unchecked.");
        output.WriteLine("Physical hardware access: None");
    }
}
