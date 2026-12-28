using System.Globalization;
using OpenVehicleLab.Core.Diagnostics.Discovery;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Cli.Commands;

/// <summary>Looks in a saved recording for bytes that move like a standard reading. It asks a car for nothing.</summary>
internal static class DiscoverCommand
{
    private const string CanUsage = "ovl discover can --workspace <dir> --session <id> [--min-r2 <decimal>] [--max-candidates <int>] [--out <json>]";
    private const string IsoTpUsage = "ovl discover isotp --workspace <dir> --session <id> [--min-r2 <decimal>] [--out <json>]";
    private const int MostCandidates = 1000;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 1 && CliArguments.IsHelpFlag(args[0]))
        {
            output.WriteLine($"Usage: {CanUsage}");
            output.WriteLine($"       {IsoTpUsage}");
            return ExitCodes.Success;
        }

        if (args is not [("can" or "isotp") and { } kind, ..])
        {
            return Usage(error);
        }

        string[] optional = kind == "can" ? ["--min-r2", "--max-candidates", "--out"] : ["--min-r2", "--out"];
        if (!CliOptionSet.TryRead(args, 1, ["--workspace", "--session"], optional, error, out Dictionary<string, string> options)
            || !TryReadLimits(options, error, out CanSignalSearchOptions limits))
        {
            return Usage(error);
        }

        string? file = options.GetValueOrDefault("--out");
        if (file is not null && !CliOutputFile.IsFree(file, error))
        {
            return ExitCodes.DestinationConflict;
        }

        try
        {
            RecordedDiscoveryInputs inputs = ReadAsync(options["--workspace"], options["--session"]).GetAwaiter().GetResult();
            string json = kind == "can" ? Can(inputs, limits, output) : IsoTp(inputs, limits, output);
            if (file is not null)
            {
                CliOutputFile.Write(file, json);
            }

            return ExitCodes.Success;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return CliFailure.Report(ex, error);
        }
    }

    private static int Usage(TextWriter error)
    {
        error.WriteLine($"Usage: {CanUsage}");
        error.WriteLine($"       {IsoTpUsage}");
        return ExitCodes.InvalidUsage;
    }

    private static bool TryReadLimits(Dictionary<string, string> options, TextWriter error, out CanSignalSearchOptions limits)
    {
        limits = new CanSignalSearchOptions();
        if (options.TryGetValue("--min-r2", out string? text))
        {
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal fit) || fit is < 0m or > 1m)
            {
                error.WriteLine("'--min-r2' is a number from 0 to 1.");
                return false;
            }

            limits = limits with { MinRSquared = fit };
        }

        if (options.TryGetValue("--max-candidates", out string? most))
        {
            if (!int.TryParse(most, NumberStyles.None, CultureInfo.InvariantCulture, out int count) || count is < 1 or > MostCandidates)
            {
                error.WriteLine($"'--max-candidates' is a whole number from 1 to {MostCandidates.ToString(CultureInfo.InvariantCulture)}.");
                return false;
            }

            limits = limits with { MaxCandidatesReturned = count };
        }

        return true;
    }

    private static Task<RecordedDiscoveryInputs> ReadAsync(string workspace, string session)
    {
        var store = new SqliteSessionStore(WorkspacePaths.ValidateWorkspaceRoot(workspace));
        string id = WorkspacePaths.ValidateSessionId(session);
        return RecordedDiscoveryReader.ReadAsync(token => store.OpenTerminalSnapshotAsync(id, cancellationToken: token));
    }

    private static string Can(RecordedDiscoveryInputs inputs, CanSignalSearchOptions limits, TextWriter output)
    {
        CanSignalSearchResult result = CanBroadcastSignalFinder.Find(inputs.Frames, inputs.Anchors, inputs.TickRates, limits);
        output.WriteLine(DiscoveryText.Warning);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"CAN IDs searched: {result.CanIdsSearched}, not searched: {result.CanIdsSkipped}{(inputs.FramesCut ? ", later frames left out" : "")}"));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Candidates: {result.Candidates.Length}"));
        foreach (CanSignalCandidate candidate in result.Candidates)
        {
            output.WriteLine(DiscoveryText.Line(candidate));
        }

        return DiscoveryJson.Can(result.Candidates);
    }

    private static string IsoTp(RecordedDiscoveryInputs inputs, CanSignalSearchOptions limits, TextWriter output)
    {
        var candidates = IsoTpCaptureCorrelator.Correlate(inputs.Responses, inputs.Anchors, inputs.TickRates, limits);
        output.WriteLine(DiscoveryText.Warning);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Candidates: {candidates.Length}"));
        foreach (IsoTpCandidate candidate in candidates)
        {
            output.WriteLine(DiscoveryText.Line(candidate));
        }

        return DiscoveryJson.IsoTp(candidates);
    }
}
