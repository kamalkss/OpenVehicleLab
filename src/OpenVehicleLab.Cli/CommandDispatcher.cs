using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core;

namespace OpenVehicleLab.Cli;

internal static class CommandDispatcher
{
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (args.Length == 0)
        {
            HelpCommand.WriteUsage(output, ProductInfo.Current);
            return ExitCodes.Success;
        }

        string first = args[0];

        if (CliArguments.IsHelpFlag(first))
        {
            if (args.Length == 1)
            {
                HelpCommand.WriteUsage(output, ProductInfo.Current);
                return ExitCodes.Success;
            }

            error.WriteLine($"Unexpected argument '{args[1]}' after '{first}'.");
            error.WriteLine("Run 'ovl --help' for usage information.");
            return ExitCodes.InvalidUsage;
        }

        string[] remaining = args[1..];

        return first switch
        {
            "preview" => PreviewCommand.Run(remaining, output, error),
            "simulate" => SimulateCommand.Run(remaining, output, error),
            "acquire" => AcquireCommand.RunAsync(remaining, output, error).GetAwaiter().GetResult(),
            "acquire-can" => AcquireCanCommand.RunAsync(remaining, output, error).GetAwaiter().GetResult(),
            "listen-reader" => ListenReaderCommand.RunAsync(remaining, output, error).GetAwaiter().GetResult(),
            "diagnose" => DiagnoseCommand.Run(remaining, output, error),
            "inspect" => InspectCommand.Run(remaining, output, error),
            "replay" => ReplayCommand.Run(remaining, output, error),
            "export" => ExportCommand.Run(remaining, output, error),
            "export-can" => ExportCanCommand.Run(remaining, output, error),
            "summary" => SummaryCommand.Run(remaining, output, error),
            "case" => CaseCommand.Run(remaining, output, error),
            "discover" => DiscoverCommand.Run(remaining, output, error),
            "obdb" => ObdbCommand.Run(remaining, output, error),
            _ => WriteUnknownCommand(first, error)
        };
    }

    private static int WriteUnknownCommand(string token, TextWriter error)
    {
        if (token.StartsWith('-'))
        {
            error.WriteLine($"Unknown option '{token}'.");
        }
        else
        {
            error.WriteLine($"Unknown command '{token}'.");
        }

        error.WriteLine("Run 'ovl --help' for usage information.");
        return ExitCodes.InvalidUsage;
    }
}
