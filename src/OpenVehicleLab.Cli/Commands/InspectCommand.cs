using System.Globalization;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

internal static class InspectCommand
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            WriteHelp(output);
            return ExitCodes.Success;
        }

        string? workspace = null;
        string? sessionId = null;
        bool requireComplete = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl inspect --help' for usage information.");
                return ExitCodes.InvalidUsage;
            }

            if (string.Equals(arg, "--workspace", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--workspace", error, out workspace))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--session", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--session", error, out sessionId))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--require-complete", StringComparison.Ordinal))
            {
                requireComplete = true;
                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'inspect'.");
            error.WriteLine("Run 'ovl inspect --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            error.WriteLine("Missing required '--workspace' option.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            error.WriteLine("Missing required '--session' option.");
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

        try
        {
            var store = new SqliteSessionStore(workspace);
            SessionInspectionSnapshot snapshot = store.InspectAsync(sessionId).AsTask().GetAwaiter().GetResult();

            output.WriteLine("OpenVehicleLab — Durable Session Inspection (Read-Only)");
            output.WriteLine();
            output.WriteLine($"Session: {snapshot.SessionId}");
            output.WriteLine($"Schema version: {snapshot.SchemaVersion}");
            output.WriteLine($"Origin: {snapshot.Provenance.Origin}");
            output.WriteLine($"Scenario: {snapshot.Provenance.ScenarioId ?? "(none)"}");
            output.WriteLine($"Scenario version: {snapshot.Provenance.ScenarioVersion ?? "(none)"}");
            output.WriteLine($"Seed: {(snapshot.Provenance.Seed.HasValue ? snapshot.Provenance.Seed.Value.ToString(CultureInfo.InvariantCulture) : "(none)")}");
            output.WriteLine($"Runtime state: {snapshot.RuntimeState}");
            output.WriteLine($"Outcome: {(snapshot.OperationalOutcome.HasValue ? snapshot.OperationalOutcome.Value.ToString() : "(none)")}");
            output.WriteLine($"Completeness: {snapshot.Completeness}");
            if (snapshot.CompletenessReasons.Length > 0)
            {
                output.WriteLine($"Completeness reasons: {string.Join(", ", snapshot.CompletenessReasons)}");
            }

            output.WriteLine($"Commit cursor: {snapshot.CommitCursor.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Clock segments: {snapshot.ClockSegmentCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Observations: {snapshot.ObservationCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Quality events: {snapshot.QualityEventCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Known lost: {snapshot.KnownLostCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Unknown loss: {snapshot.HasUnknownLoss}");
            output.WriteLine($"Journal mode: {snapshot.EffectiveJournalMode}");
            output.WriteLine();
            output.WriteLine("Physical hardware access: None");

            if (requireComplete && snapshot.Completeness != CompletenessStatus.Complete)
            {
                error.WriteLine($"Session '{snapshot.SessionId}' completeness is '{snapshot.Completeness}', not 'Complete'.");
                return ExitCodes.IncompleteSession;
            }

            return ExitCodes.Success;
        }
        catch (FileNotFoundException ex)
        {
            error.WriteLine($"Session not found: {ex.Message}");
            return ExitCodes.SessionNotFound;
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid argument: {ex.Message}");
            return ExitCodes.InvalidUsage;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Storage inspection failed: {ex.Message}");
            return ExitCodes.StorageError;
        }
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: ovl inspect --workspace <path> --session <id> [--require-complete]");
        output.WriteLine();
        output.WriteLine("Inspects a durable SQLite session in strictly read-only mode without mutating the database.");
    }
}
