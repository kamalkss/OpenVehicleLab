using OpenVehicleLab.Core.Diagnostics.Rules;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Writes one recording as a case archive, and checks such an archive against its manifest.</summary>
internal static class CaseCommand
{
    private const string ExportUsage = "ovl case export --workspace <dir> --session <id> --out <file.ovlcase.zip> [--limits <file>]";
    private const string VerifyUsage = "ovl case verify <file.ovlcase.zip> [--expected-manifest-sha256 <hex>]";
    private const string ExpectedOption = "--expected-manifest-sha256";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine($"Usage: {ExportUsage}");
            output.WriteLine($"       {VerifyUsage}");
            return ExitCodes.Success;
        }

        return args switch
        {
            ["export", ..] => Export(args, output, error),
            ["verify", { } path, ..] when !path.StartsWith('-') => Verify(args, path, output, error),
            _ => Usage(error),
        };
    }

    private static int Usage(TextWriter error)
    {
        error.WriteLine($"Usage: {ExportUsage}");
        error.WriteLine($"       {VerifyUsage}");
        return ExitCodes.InvalidUsage;
    }

    private static int Export(string[] args, TextWriter output, TextWriter error)
    {
        if (!CliOptionSet.TryRead(args, 1, ["--workspace", "--session", "--out"], ["--limits"], error, out Dictionary<string, string> options))
        {
            return Usage(error);
        }

        if (File.Exists(options["--out"]))
        {
            error.WriteLine("The output file exists already. It was not changed.");
            return ExitCodes.DestinationConflict;
        }

        RuleThresholdPack? limits = null;
        if (options.TryGetValue("--limits", out string? limitsFile))
        {
            RuleThresholdPackLoadResult loaded = RuleThresholdPackLoader.LoadFromFile(limitsFile);
            if (!loaded.Errors.IsEmpty)
            {
                error.WriteLine("The limits file was refused: " + string.Join(" ", loaded.Errors.Select(ShareSafeText.Scrub)));
                return ExitCodes.InvalidUsage;
            }

            limits = loaded.Pack;
        }

        try
        {
            string id = WorkspacePaths.ValidateSessionId(options["--session"]);
            SessionReport report = ReadAsync(options["--workspace"], id, limits).GetAwaiter().GetResult();
            string manifest = CaseArchiveFileWriter.Write(options["--out"], SessionCaseBuilder.Build(report, id, CliVersion.Current, DateTimeOffset.UtcNow));
            output.WriteLine("Case archive written.");
            output.WriteLine($"Manifest SHA-256: {manifest}");
            output.WriteLine("Keep this sum apart from the archive: the archive is not signed.");
            return ExitCodes.Success;
        }
        catch (InvalidOperationException ex)
        {
            // A refusal of the writer names the entry, never what is in it.
            error.WriteLine($"Nothing was written. {ex.Message}");
            return ExitCodes.ExportFailed;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return CliFailure.Report(ex, error);
        }
    }

    private static async Task<SessionReport> ReadAsync(string workspace, string sessionId, RuleThresholdPack? limits)
    {
        var store = new SqliteSessionStore(WorkspacePaths.ValidateWorkspaceRoot(workspace));
        SessionInspectionSnapshot snapshot = await store.InspectAsync(sessionId).ConfigureAwait(false);
        return await SessionReport.BuildAsync(
            token => store.OpenTerminalSnapshotAsync(sessionId, cancellationToken: token), snapshot.CreatedUtc, thresholds: limits).ConfigureAwait(false);
    }

    private static int Verify(string[] args, string path, TextWriter output, TextWriter error)
    {
        if (!CliOptionSet.TryRead(args, 2, [], [ExpectedOption], error, out Dictionary<string, string> options))
        {
            return Usage(error);
        }

        string? expected = options.GetValueOrDefault(ExpectedOption);
        if (expected is not null && (expected.Length != 64 || !expected.All(char.IsAsciiHexDigit)))
        {
            error.WriteLine($"'{ExpectedOption}' must be 64 hex digits.");
            return ExitCodes.InvalidUsage;
        }

        CaseVerification result = CaseArchiveVerifier.Verify(path);
        bool sumMatches = expected is null || string.Equals(expected, result.ManifestSha256, StringComparison.OrdinalIgnoreCase);
        Write(result, sumMatches, output);
        return result.IsValid && sumMatches ? ExitCodes.Success : ExitCodes.VerificationFailed;
    }

    private static void Write(CaseVerification result, bool sumMatches, TextWriter output)
    {
        output.WriteLine(result.IsValid && sumMatches ? "Valid: every file matches the manifest." : "NOT valid.");
        if (result.Problem is { } problem)
        {
            output.WriteLine(problem);
        }

        WriteNames("Missing", result.MissingFiles, output);
        WriteNames("Unexpected", result.UnexpectedFiles, output);
        WriteNames("Changed", result.TamperedFiles, output);
        if (result.ManifestSha256 is { } sum)
        {
            output.WriteLine($"Manifest SHA-256: {sum}");
        }

        if (!sumMatches)
        {
            output.WriteLine("The manifest does not match the expected sum.");
        }
    }

    // Names come from an untrusted file, so control characters do not reach the terminal.
    private static void WriteNames(string kind, IEnumerable<string> names, TextWriter output)
    {
        foreach (string name in names)
        {
            output.WriteLine($"{kind}: {string.Concat(name.Select(static c => char.IsControl(c) ? '?' : c))}");
        }
    }
}
