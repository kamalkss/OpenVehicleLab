using System.Globalization;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

internal static class SimulateCommand
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            WriteHelp(output);
            return ExitCodes.Success;
        }

        string? scenarioId = null;
        ulong? seed = null;
        string? workspace = null;
        string? sessionId = null;
        int? batchSize = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl simulate --help' for usage information.");
                return ExitCodes.InvalidUsage;
            }

            if (string.Equals(arg, "--scenario", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--scenario", error, out scenarioId))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--seed", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--seed", error, out string rawSeed))
                {
                    return ExitCodes.InvalidUsage;
                }

                if (!ulong.TryParse(rawSeed, NumberStyles.None, CultureInfo.InvariantCulture, out ulong parsedSeed))
                {
                    error.WriteLine($"Invalid unsigned 64-bit seed '{rawSeed}'.");
                    return ExitCodes.InvalidUsage;
                }

                seed = parsedSeed;
                continue;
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

            if (string.Equals(arg, "--batch-size", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--batch-size", error, out string rawBatch))
                {
                    return ExitCodes.InvalidUsage;
                }

                if (!int.TryParse(rawBatch, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedBatch) || parsedBatch <= 0)
                {
                    error.WriteLine($"Invalid positive integer batch size '{rawBatch}'.");
                    return ExitCodes.InvalidUsage;
                }

                batchSize = parsedBatch;
                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'simulate'.");
            error.WriteLine("Run 'ovl simulate --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            error.WriteLine($"Missing required '--scenario' option. Available scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(workspace))
        {
            error.WriteLine("Missing required '--workspace' option.");
            return ExitCodes.InvalidUsage;
        }

        if (!ScenarioCatalog.IsKnown(scenarioId))
        {
            error.WriteLine($"Unknown scenario '{scenarioId}'. Available scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}.");
            return ExitCodes.InvalidUsage;
        }

        ulong effectiveSeed = seed ?? 42UL;
        string effectiveSessionId = sessionId ?? $"sim-{scenarioId}-{effectiveSeed.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            WorkspacePaths.ValidateSessionId(effectiveSessionId);
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid session id '{effectiveSessionId}': {ex.Message}");
            return ExitCodes.InvalidUsage;
        }

        RecordingOptions options = batchSize.HasValue
            ? new RecordingOptions { BatchRecordLimit = batchSize.Value }
            : RecordingOptions.Default;

        try
        {
            var store = new SqliteSessionStore(workspace);
            IObservationSource source = ScenarioCatalog.CreateObservationSource(scenarioId, effectiveSeed);
            RecordingResult result;
            try
            {
                result = RecordingCoordinator.RecordAsync(source, store, options, effectiveSessionId).GetAwaiter().GetResult();
            }
            finally
            {
                source.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            if (result.FailureDetail is not null)
            {
                error.WriteLine($"Recording failed: {result.FailureDetail}");
                error.WriteLine($"Session: {result.SessionId}. Inspect the persisted state before recovery.");
                return ExitCodes.RecordingFailed;
            }

            SessionInspectionSnapshot snapshot = store.InspectAsync(effectiveSessionId).AsTask().GetAwaiter().GetResult();
            ICommittedEvidenceReader reader = store.OpenTerminalSnapshotAsync(effectiveSessionId).AsTask().GetAwaiter().GetResult();
            string digest;
            try
            {
                digest = ReplayEngine.ReplayAsync(reader).GetAwaiter().GetResult().EvidenceDigest;
            }
            finally
            {
                reader.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }

            output.WriteLine("OpenVehicleLab — Synthetic Evidence Recording");
            output.WriteLine();
            output.WriteLine($"Session: {result.SessionId}");
            output.WriteLine($"Origin: {snapshot.Provenance.Origin}");
            output.WriteLine($"Scenario: {snapshot.Provenance.ScenarioId}");
            output.WriteLine($"Scenario version: {snapshot.Provenance.ScenarioVersion}");
            output.WriteLine($"Seed: {(snapshot.Provenance.Seed?.ToString(CultureInfo.InvariantCulture) ?? effectiveSeed.ToString(CultureInfo.InvariantCulture))}");
            output.WriteLine($"Runtime state: {result.FinalRuntimeState}");
            output.WriteLine($"Outcome: {result.OperationalOutcome}");
            output.WriteLine($"Completeness: {result.Completeness}");
            if (result.CompletenessReasons.Length > 0)
            {
                output.WriteLine($"Completeness reasons: {string.Join(", ", result.CompletenessReasons)}");
            }

            output.WriteLine($"Committed cursor: {result.CommittedCursor.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Clock segments: {snapshot.ClockSegmentCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Observations: {snapshot.ObservationCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Quality events: {snapshot.QualityEventCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Known lost: {snapshot.KnownLostCount.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Unknown loss: {snapshot.HasUnknownLoss}");
            output.WriteLine($"Journal mode: {snapshot.EffectiveJournalMode}");
            output.WriteLine($"Evidence digest: {digest}");
            output.WriteLine();
            output.WriteLine($"Persistence: SQLite ({WorkspacePaths.GetDatabasePath(workspace, effectiveSessionId)})");
            output.WriteLine("Physical hardware access: None");

            return ExitCodes.Success;
        }
        catch (ArgumentException ex)
        {
            error.WriteLine($"Invalid argument: {ex.Message}");
            return ExitCodes.InvalidUsage;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            error.WriteLine($"Recording failed: {ex.Message}");
            return ExitCodes.RecordingFailed;
        }
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: ovl simulate --scenario <id> --workspace <path> [--seed <u64>] [--session <id>] [--batch-size <n>]");
        output.WriteLine();
        output.WriteLine($"Scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}");
        output.WriteLine("Default seed: 42");
    }
}
