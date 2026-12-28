using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Offline diagnostic investigation command operating on durable SQLite sessions, fixtures, or manual DTCs.</summary>
internal static class DiagnoseCommand
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            WriteHelp(output);
            return ExitCodes.Success;
        }

        var manualDtcs = new List<string>();
        string? fixturePath = null;
        string? caseId = null;
        string? workspace = null;
        string? sessionId = null;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl diagnose --help' for usage information.");
                return ExitCodes.InvalidUsage;
            }

            if (string.Equals(arg, "--dtc", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--dtc", error, out string dtc))
                {
                    return ExitCodes.InvalidUsage;
                }

                if (!ObdDtcParser.TryParseManual(dtc, out _, out string? dtcError))
                {
                    error.WriteLine($"Invalid '--dtc' value: {dtcError}");
                    return ExitCodes.InvalidUsage;
                }

                manualDtcs.Add(dtc);
                continue;
            }

            if (string.Equals(arg, "--fixture", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--fixture", error, out fixturePath))
                {
                    return ExitCodes.InvalidUsage;
                }

                continue;
            }

            if (string.Equals(arg, "--case", StringComparison.Ordinal))
            {
                if (!CliArguments.TryReadValue(args, ref i, "--case", error, out caseId))
                {
                    return ExitCodes.InvalidUsage;
                }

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

            error.WriteLine($"Unknown option '{arg}' for 'diagnose'.");
            error.WriteLine("Run 'ovl diagnose --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (!string.IsNullOrWhiteSpace(workspace) || !string.IsNullOrWhiteSpace(sessionId))
        {
            if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(sessionId))
            {
                error.WriteLine("Both '--workspace' and '--session' are required when investigating a durable SQLite session.");
                return ExitCodes.InvalidUsage;
            }

            if (!string.IsNullOrWhiteSpace(fixturePath))
            {
                error.WriteLine("'--workspace/--session' cannot be combined with '--fixture'.");
                return ExitCodes.InvalidUsage;
            }

            try
            {
                WorkspacePaths.ValidateSessionId(sessionId);
                var store = new SqliteSessionStore(workspace);
                ICommittedEvidenceReader reader = store.OpenTerminalSnapshotAsync(sessionId).AsTask().GetAwaiter().GetResult();
                DiagnosticInvestigationReport sessionReport;
                try
                {
                    sessionReport = DiagnosticSessionReplay
                        .InvestigateSessionAsync(reader, vehicleProfile: null, manualDtcs)
                        .GetAwaiter()
                        .GetResult();
                }
                finally
                {
                    reader.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }

                DiagnosticReportFormatter.Write(output, sessionReport);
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
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"Diagnostic replay failed: {ex.Message}");
                return ExitCodes.StorageError;
            }
        }

        if (manualDtcs.Count == 0 && string.IsNullOrWhiteSpace(fixturePath))
        {
            error.WriteLine("Provide '--workspace <path> --session <id>', '--fixture <path>', or '--dtc <code>'.");
            error.WriteLine("Run 'ovl diagnose --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (caseId is not null && string.IsNullOrWhiteSpace(fixturePath))
        {
            error.WriteLine("'--case' requires '--fixture <path>'.");
            return ExitCodes.InvalidUsage;
        }

        var responses = new List<DiagnosticResponseEnvelope>();
        string? selectedCaseLabel = null;
        var origin = EvidenceOrigin.Unknown;
        if (!string.IsNullOrWhiteSpace(fixturePath))
        {
            if (!DiagnosticFixtureLoader.TryLoadCase(fixturePath, caseId, responses, manualDtcs, out selectedCaseLabel, out origin, out string? loadError))
            {
                error.WriteLine(loadError);
                return ExitCodes.InvalidUsage;
            }
        }

        DiagnosticInvestigationReport report = OfflineDiagnosticInvestigator.Investigate(
            VehicleApplicabilityProfile.Unknown,
            manualDtcs,
            responses,
            sessionOrigin: origin);

        DiagnosticReportFormatter.Write(output, report, selectedCaseLabel);
        return ExitCodes.Success;
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage:");
        output.WriteLine("  ovl diagnose --workspace <path> --session <id> [--dtc <code>]");
        output.WriteLine("  ovl diagnose [--dtc <code>] [--fixture <path> [--case <case-id>]]");
        output.WriteLine();
        output.WriteLine("Investigates persisted SQLite diagnostic sessions, manually entered DTCs, and offline fixtures without touching hardware.");
    }
}
