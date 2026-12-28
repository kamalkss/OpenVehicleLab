using System.Globalization;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

internal static class ReplayCommand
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
        string? decoderAlias = null;
        bool requireComplete = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl replay --help' for usage information.");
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

            if (string.Equals(arg, "--decoder", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--decoder", error, out decoderAlias))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--digest", StringComparison.Ordinal))
            {
                continue;
            }

            if (string.Equals(arg, "--require-complete", StringComparison.Ordinal))
            {
                requireComplete = true;
                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'replay'.");
            error.WriteLine("Run 'ovl replay --help' for usage information.");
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

        ISyntheticDecoder? decoder = null;
        if (!string.IsNullOrWhiteSpace(decoderAlias))
        {
            if (!SyntheticDecoderRegistry.TryResolve(decoderAlias, out decoder) || decoder is null)
            {
                error.WriteLine($"Unknown decoder '{decoderAlias}'. Supported decoders: {string.Join(", ", SyntheticDecoderRegistry.KnownAliases)}.");
                return ExitCodes.InvalidUsage;
            }
        }

        try
        {
            var store = new SqliteSessionStore(workspace);
            ReplaySummary summary;
            ICommittedEvidenceReader reader = store.OpenTerminalSnapshotAsync(sessionId).AsTask().GetAwaiter().GetResult();
            try
            {
                summary = ReplayEngine.ReplayAsync(reader, decoder).GetAwaiter().GetResult();
            }
            finally
            {
                reader.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            output.WriteLine("OpenVehicleLab — Deterministic Read-Only Replay");
            output.WriteLine();
            output.WriteLine($"Session: {summary.SessionId}");
            output.WriteLine($"Origin: {summary.Origin}");
            output.WriteLine($"Acquisition method: {summary.AcquisitionMethod}");
            output.WriteLine("Replay scope: TerminalSnapshot");
            output.WriteLine($"Schema version: {summary.SchemaVersion}");
            output.WriteLine($"Canonical version: {summary.CanonicalVersion}");
            output.WriteLine($"Runtime state: {summary.RuntimeState}");
            output.WriteLine($"Outcome: {summary.OperationalOutcome}");
            output.WriteLine($"Completeness: {summary.Completeness}");
            if (summary.CompletenessReasons.Length > 0)
            {
                output.WriteLine($"Completeness reasons: {string.Join(", ", summary.CompletenessReasons)}");
            }

            output.WriteLine($"Commit cursor: {summary.CommitCursor.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Clock segments: {summary.ClockSegmentCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Observations: {summary.ObservationCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Quality events: {summary.QualityEventCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Known lost: {summary.KnownLostCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Unknown loss: {summary.HasUnknownLoss}");
            output.WriteLine($"Unknown tail: {summary.HasUnknownTail}");
            output.WriteLine($"Evidence digest: {summary.EvidenceDigest}");

            if (decoder is not null)
            {
                output.WriteLine($"Decoder: {summary.DecoderId}@{summary.DecoderVersion}");
                output.WriteLine($"Definition: {summary.DefinitionId}@{summary.DefinitionVersion}");
                output.WriteLine($"Interpreted records: {summary.InterpretedRecordCount.ToString(CultureInfo.InvariantCulture)}");
                output.WriteLine($"Failed interpretations: {summary.FailedInterpretationCount.ToString(CultureInfo.InvariantCulture)}");
                output.WriteLine($"Interpretation digest: {summary.InterpretationDigest}");
            }

            output.WriteLine();
            output.WriteLine("Physical hardware access: None");

            if (requireComplete && summary.Completeness != CompletenessStatus.Complete)
            {
                error.WriteLine($"Session '{summary.SessionId}' completeness is '{summary.Completeness}', not 'Complete'.");
                return ExitCodes.IncompleteSession;
            }

            return ExitCodes.Success;
        }
        catch (FileNotFoundException ex)
        {
            error.WriteLine($"Session not found: {ex.Message}");
            return ExitCodes.SessionNotFound;
        }
        catch (InvalidOperationException ex)
        {
            error.WriteLine($"Replay rejected: {ex.Message}");
            return ExitCodes.NonTerminalSession;
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid argument: {ex.Message}");
            return ExitCodes.InvalidUsage;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            error.WriteLine($"Replay failed: {ex.Message}");
            return ExitCodes.StorageError;
        }
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: ovl replay --workspace <path> --session <id> [--digest] [--decoder <v1|v2>] [--require-complete]");
        output.WriteLine();
        output.WriteLine($"Decoders: {string.Join(", ", SyntheticDecoderRegistry.KnownAliases)}");
    }
}
