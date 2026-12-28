using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Writes a summary of one saved recording that is safe to send to someone else (CAR-47).</summary>
internal static class SummaryCommand
{
    private const string Usage = "Usage: ovl summary --workspace <path> --session <id>";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine(Usage);
            return ExitCodes.Success;
        }

        string? workspace = null;
        string? sessionId = null;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--workspace" or "--session")
            {
                string option = args[i];
                if (!CliArguments.TryReadValue(args, ref i, option, error, out string value))
                {
                    return ExitCodes.InvalidUsage;
                }

                if (option == "--workspace")
                {
                    workspace = value;
                }
                else
                {
                    sessionId = value;
                }

                continue;
            }

            error.WriteLine($"Unknown argument '{args[i]}'.");
            error.WriteLine(Usage);
            return ExitCodes.InvalidUsage;
        }

        if (workspace is null || sessionId is null)
        {
            error.WriteLine(Usage);
            return ExitCodes.InvalidUsage;
        }

        try
        {
            output.Write(BuildAsync(workspace, sessionId).GetAwaiter().GetResult());
            return ExitCodes.Success;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Errors can name folders, and this output is meant to be passed on.
            error.WriteLine($"The recording could not be read ({ex.GetType().Name}).");
            return ExitCodes.UnexpectedError;
        }
    }

    private static async Task<string> BuildAsync(string workspace, string sessionId)
    {
        var store = new SqliteSessionStore(WorkspacePaths.ValidateWorkspaceRoot(workspace));
        string id = WorkspacePaths.ValidateSessionId(sessionId);
        SessionReport report = await SessionReport.BuildAsync(token => store.OpenTerminalSnapshotAsync(id, cancellationToken: token)).ConfigureAwait(false);
        return report.WriteSummary();
    }
}
