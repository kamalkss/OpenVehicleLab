using System.Globalization;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Canonical;
using OpenVehicleLab.Core.Simulation;

namespace OpenVehicleLab.Cli.Commands;

internal static class PreviewCommand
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

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (CliArguments.IsHelpFlag(arg))
            {
                error.WriteLine($"Unexpected extra arguments with '{arg}'.");
                error.WriteLine("Run 'ovl preview --help' for usage information.");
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

            error.WriteLine($"Unknown option '{arg}' for 'preview'.");
            error.WriteLine("Run 'ovl preview --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        if (string.IsNullOrWhiteSpace(scenarioId))
        {
            error.WriteLine($"Missing required '--scenario' option. Available scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}.");
            return ExitCodes.InvalidUsage;
        }

        if (!ScenarioCatalog.IsKnown(scenarioId))
        {
            error.WriteLine($"Unknown scenario '{scenarioId}'. Available scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}.");
            return ExitCodes.InvalidUsage;
        }

        ulong effectiveSeed = seed ?? 42UL;
        IObservationSource source = ScenarioCatalog.CreateObservationSource(scenarioId, effectiveSeed);
        AssembledEvidenceSession session;
        try
        {
            session = InMemoryEvidenceAssembler.AssembleAsync(source).GetAwaiter().GetResult();
        }
        finally
        {
            source.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        string digest = CanonicalEvidenceEncoder.EncodeAndHash(session);

        output.WriteLine("OpenVehicleLab — Synthetic Evidence Preview");
        output.WriteLine();
        output.WriteLine($"Origin: {session.Provenance.Origin}");
        output.WriteLine($"Scenario: {session.Provenance.ScenarioId}");
        output.WriteLine($"Scenario version: {session.Provenance.ScenarioVersion}");
        output.WriteLine($"Seed: {(session.Provenance.Seed?.ToString(CultureInfo.InvariantCulture) ?? effectiveSeed.ToString(CultureInfo.InvariantCulture))}");
        output.WriteLine($"Clock segments: {session.ClockSegments.Length.ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"Observations: {session.ObservationCount.ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"Quality events: {session.QualityEventCount.ToString(CultureInfo.InvariantCulture)}");
        output.WriteLine($"Completeness: {session.Completeness}");
        output.WriteLine($"Evidence digest: {digest}");
        output.WriteLine();
        output.WriteLine("Persistence: None");
        output.WriteLine("Physical hardware access: None");
        return ExitCodes.Success;
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("Usage: ovl preview --scenario <id> [--seed <u64>]");
        output.WriteLine();
        output.WriteLine($"Scenarios: {string.Join(", ", ScenarioCatalog.KnownScenarioIds)}");
        output.WriteLine("Default seed: 42");
    }
}
