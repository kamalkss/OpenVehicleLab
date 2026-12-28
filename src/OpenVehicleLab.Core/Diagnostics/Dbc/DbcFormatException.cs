namespace OpenVehicleLab.Core.Diagnostics.Dbc;

/// <summary>Stops the parser at the first problem. It never leaves <see cref="DbcParser"/>.</summary>
internal sealed class DbcFormatException(int lineNumber, string message) : Exception(message)
{
    public int LineNumber { get; } = lineNumber;
}
