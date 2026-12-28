using OpenVehicleLab.Cli;

try
{
    return CommandDispatcher.Run(args, Console.Out, Console.Error);
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    Console.Error.WriteLine($"Unexpected internal error: {ex.Message}");
    return ExitCodes.UnexpectedError;
}
