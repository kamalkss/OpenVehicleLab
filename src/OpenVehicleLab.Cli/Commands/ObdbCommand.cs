using System.Globalization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Core.Diagnostics.Import;
using OpenVehicleLab.Core.Export;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Imports a signalset of the person as unverified candidates, and checks one candidate against a recording.</summary>
internal static class ObdbCommand
{
    private const string ImportUsage = "ovl obdb import --in <signalset.json> --make <maker> --model <model> [--year <yyyy>] --out <pack.v2.json>";
    private const string VerifyUsage =
        "ovl obdb verify-anchor --pack <pack.v2.json> --workspace <dir> --session <id> --signal <signalId> --anchor <obdSignalId> --calid <calid> [--out <promoted.v2.json>]";

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine($"Usage: {ImportUsage}");
            output.WriteLine($"       {VerifyUsage}");
            return ExitCodes.Success;
        }

        try
        {
            return args switch
            {
                ["import", ..] => Import(args, output, error),
                ["verify-anchor", ..] => VerifyAnchor(args, output, error),
                _ => Usage(error),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return CliFailure.Report(ex, error);
        }
    }

    private static int Usage(TextWriter error)
    {
        error.WriteLine($"Usage: {ImportUsage}");
        error.WriteLine($"       {VerifyUsage}");
        return ExitCodes.InvalidUsage;
    }

    private static int Import(string[] args, TextWriter output, TextWriter error)
    {
        if (!CliOptionSet.TryRead(args, 1, ["--in", "--make", "--model", "--out"], ["--year"], error, out Dictionary<string, string> options))
        {
            return Usage(error);
        }

        int? year = null;
        if (options.TryGetValue("--year", out string? text))
        {
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number is < 1980 or > 2100)
            {
                error.WriteLine("'--year' is a year from 1980 to 2100.");
                return ExitCodes.InvalidUsage;
            }

            year = number;
        }

        if (!CliOutputFile.IsFree(options["--out"], error))
        {
            return ExitCodes.DestinationConflict;
        }

        ObdbImportResult result = ObdbSignalsetFile.Import(options["--in"], new ObdbImportOptions(options["--make"], options["--model"], year));
        WriteImport(result, output);
        if (result.Pack is null)
        {
            error.WriteLine("Nothing could be imported. No file was written.");
            return ExitCodes.ExportFailed;
        }

        CliOutputFile.Write(options["--out"], VehicleDefinitionPackWriter.Write(result.Pack));
        output.WriteLine("Every imported signal is a level 0 candidate: it shows no value and is never asked for.");
        return ExitCodes.Success;
    }

    private static void WriteImport(ObdbImportResult result, TextWriter output)
    {
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Imported: {result.Pack?.Signals.Length ?? 0}"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Skipped: {result.Skipped.Length}"));
        foreach (ObdbSkippedItem item in result.Skipped)
        {
            output.WriteLine($"  {item.Item}: {item.Reason}");
        }

        foreach (string problem in result.Errors)
        {
            output.WriteLine(ShareSafeText.Scrub(problem));
        }
    }

    private static int VerifyAnchor(string[] args, TextWriter output, TextWriter error)
    {
        if (!CliOptionSet.TryRead(args, 1, ["--pack", "--workspace", "--session", "--signal", "--anchor", "--calid"], ["--out"], error, out Dictionary<string, string> options))
        {
            return Usage(error);
        }

        string? file = options.GetValueOrDefault("--out");
        if (file is not null && !CliOutputFile.IsFree(file, error))
        {
            return ExitCodes.DestinationConflict;
        }

        VehicleDefinitionValidationResult loaded = VehicleDefinitionLoader.LoadFromFile(options["--pack"]);
        if (!loaded.IsValid || loaded.Pack is null)
        {
            error.WriteLine("The pack was refused: " + string.Join(" ", loaded.Errors.Select(ShareSafeText.Scrub)));
            return ExitCodes.InvalidUsage;
        }

        SignalCheckOutcome outcome = RecordedSignalCheck.Run(
            loaded.Pack, options["--signal"], options["--anchor"], options["--calid"],
            ReadAsync(options["--workspace"], options["--session"]).GetAwaiter().GetResult());
        output.WriteLine($"{(outcome.Passed ? "Passed" : "NOT passed")}: {outcome.Reason}");
        if (outcome.Promoted is null)
        {
            return ExitCodes.VerificationFailed;
        }

        if (file is not null)
        {
            CliOutputFile.Write(file, VehicleDefinitionPackWriter.Write(outcome.Promoted));
            output.WriteLine("The signal is at level 2 in the written pack, bound to that calibration.");
        }

        return ExitCodes.Success;
    }

    private static Task<RecordedDiscoveryInputs> ReadAsync(string workspace, string session)
    {
        var store = new SqliteSessionStore(WorkspacePaths.ValidateWorkspaceRoot(workspace));
        string id = WorkspacePaths.ValidateSessionId(session);
        return RecordedDiscoveryReader.ReadAsync(token => store.OpenTerminalSnapshotAsync(id, cancellationToken: token));
    }
}
