using System.Globalization;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Interpretation;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

internal static class ExportCommand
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
        string? format = null;
        string? destination = null;
        string? decoderAlias = null;
        bool requireComplete = false;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl export --help' for usage information.");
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

            if (string.Equals(arg, "--format", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--format", error, out format))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--output", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--output", error, out destination))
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

            if (string.Equals(arg, "--require-complete", StringComparison.Ordinal))
            {
                requireComplete = true;
                continue;
            }

            error.WriteLine($"Unknown option '{arg}' for 'export'.");
            error.WriteLine("Run 'ovl export --help' for usage information.");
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

        if (string.IsNullOrWhiteSpace(format))
        {
            error.WriteLine("Missing required '--format' option. Supported formats: csv, sqlite.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(destination))
        {
            error.WriteLine("Missing required '--output' option.");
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

        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
        {
            return RunCsvExport(workspace, sessionId, destination, decoderAlias, requireComplete, output, error);
        }

        if (string.Equals(format, "sqlite", StringComparison.OrdinalIgnoreCase))
        {
            return RunSqliteExport(workspace, sessionId, destination, decoderAlias, requireComplete, output, error);
        }

        error.WriteLine($"Unknown export format '{format}'. Supported formats: csv, sqlite.");
        return ExitCodes.InvalidUsage;
    }

    private static int RunCsvExport(
        string workspace,
        string sessionId,
        string destination,
        string? decoderAlias,
        bool requireComplete,
        TextWriter output,
        TextWriter error)
    {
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
            ICommittedEvidenceReader reader = store.OpenTerminalSnapshotAsync(sessionId).AsTask().GetAwaiter().GetResult();
            try
            {
                if (requireComplete && reader.Header.Completeness != CompletenessStatus.Complete)
                {
                    error.WriteLine($"Session '{reader.Header.SessionId}' completeness is '{reader.Header.Completeness}', not 'Complete'.");
                    return ExitCodes.IncompleteSession;
                }

                CsvExportResult exported = CsvEvidenceExporter.ExportAsync(reader, destination, decoder).GetAwaiter().GetResult();
                output.WriteLine("OpenVehicleLab — CSV Evidence Export");
                output.WriteLine();
                output.WriteLine($"Session: {sessionId}");
                output.WriteLine($"Format: {exported.ExportFormatVersion}");
                output.WriteLine($"Output directory: {exported.OutputDirectory}");
                output.WriteLine($"Exported rows: {exported.ExportedRowCount.ToString(CultureInfo.InvariantCulture)}");
                output.WriteLine($"Completeness: {exported.Completeness}");
                output.WriteLine($"Evidence digest: {exported.EvidenceDigest}");
                if (exported.InterpretationDigest is not null)
                {
                    output.WriteLine($"Decoder: {exported.DecoderId}@{exported.DecoderVersion}");
                    output.WriteLine($"Interpretation digest: {exported.InterpretationDigest}");
                }

                output.WriteLine($"CSV artifact checksum: {exported.CsvArtifactSha256}");
                output.WriteLine("Limitations: CSV is a lossy projection; SQLite snapshot remains authoritative.");
                output.WriteLine("Physical hardware access: None");
                return ExitCodes.Success;
            }
            finally
            {
                reader.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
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
            error.WriteLine($"CSV export failed: {ex.Message}");
            return ExitCodes.ExportFailed;
        }
    }

    private static int RunSqliteExport(
        string workspace,
        string sessionId,
        string destination,
        string? decoderAlias,
        bool requireComplete,
        TextWriter output,
        TextWriter error)
    {
        if (!string.IsNullOrWhiteSpace(decoderAlias))
        {
            error.WriteLine("Option '--decoder' is not applicable to '--format sqlite' (SQLite snapshots preserve original raw evidence).");
            return ExitCodes.InvalidUsage;
        }

        try
        {
            if (requireComplete)
            {
                var store = new SqliteSessionStore(workspace);
                ICommittedEvidenceReader checkReader = store.OpenTerminalSnapshotAsync(sessionId).AsTask().GetAwaiter().GetResult();
                try
                {
                    if (checkReader.Header.Completeness != CompletenessStatus.Complete)
                    {
                        error.WriteLine($"Session '{checkReader.Header.SessionId}' completeness is '{checkReader.Header.Completeness}', not 'Complete'.");
                        return ExitCodes.IncompleteSession;
                    }
                }
                finally
                {
                    checkReader.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }

            SqliteSnapshotExportResult snapshot = SqliteSnapshotExporter
                .ExportTerminalSnapshotAsync(workspace, sessionId, destination)
                .GetAwaiter().GetResult();

            output.WriteLine("OpenVehicleLab — Consistent SQLite Snapshot Export");
            output.WriteLine();
            output.WriteLine($"Session: {snapshot.SessionId}");
            output.WriteLine("Format: sqlite-snapshot-1.0");
            output.WriteLine($"Output file: {snapshot.DestinationPath}");
            output.WriteLine($"Commit cursor: {snapshot.CommitCursor.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine($"Completeness: {snapshot.Completeness}");
            output.WriteLine($"Evidence digest: {snapshot.EvidenceDigest}");
            output.WriteLine($"Artifact checksum: {snapshot.ArtifactSha256}");
            output.WriteLine($"Artifact bytes: {snapshot.ArtifactByteLength.ToString(CultureInfo.InvariantCulture)}");
            output.WriteLine("Physical hardware access: None");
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
        catch (IOException ex) when (ex.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase) || ex.Message.Contains("alias", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine($"Destination conflict: {ex.Message}");
            return ExitCodes.DestinationConflict;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            error.WriteLine($"SQLite snapshot export failed: {ex.Message}");
            return ExitCodes.ExportFailed;
        }
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: ovl export --workspace <path> --session <id> --format <csv|sqlite> --output <path> [--decoder <v1|v2>] [--require-complete]");
        output.WriteLine();
        output.WriteLine("Formats: csv (directory with observations.csv + manifest.json), sqlite (consistent verified backup file)");
        output.WriteLine($"Decoders (csv only): {string.Join(", ", SyntheticDecoderRegistry.KnownAliases)}");
    }
}
