using System.Text;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// The last check before any text leaves for a reader or an adapter. Every transport uses this one, so the rules
/// cannot differ between USB, serial Bluetooth and Bluetooth LE.
/// </summary>
/// <param name="checkCommands">The only commands accepted while checking an adapter, or null for a link that reads.</param>
internal sealed class ApprovedCommandGate(
    bool genericAdapter,
    IReadOnlyList<string>? checkCommands,
    Func<DateTimeOffset> clock,
    DateTimeOffset deadline)
{
    public static readonly IReadOnlyList<string> BluetoothCheckCommands = ["ATZ", "ATE0", "ATI", "ATRV", "ATAT1"];
    public static readonly IReadOnlyList<string> AdapterCheckCommands = [.. BluetoothCheckCommands, "STI"];

    /// <summary>The bytes to send for one approved command, given with its single trailing carriage return.</summary>
    /// <exception cref="InvalidOperationException">The text is not approved for this link.</exception>
    /// <exception cref="IOException">The permitted time has ended.</exception>
    public byte[] Encode(string commandWithTerminator)
    {
        ArgumentNullException.ThrowIfNull(commandWithTerminator);
        string command = commandWithTerminator.EndsWith('\r') ? commandWithTerminator[..^1] : string.Empty;

        // The session already checks this. Repeated here because this is the last step before the wire. The text must
        // match exactly: an adapter runs each line by itself, so a hidden line break would send a different command.
        bool approved = ElmOperationPolicy.TryGetApprovedByCommand(command, out ElmApprovedOperation? operation)
            && string.Equals(operation!.WireCommand, command, StringComparison.Ordinal);
        // Two forms only a commercial adapter is sent: a reply count after one value, and several values at once.
        if (!approved && !(genericAdapter
            && (ElmOperationPolicy.IsReplyCountForm(command) || ElmOperationPolicy.IsBatchForm(command))))
        {
            throw new InvalidOperationException("Only approved read commands may be sent to the car reader.");
        }

        if (checkCommands is not null)
        {
            if (!checkCommands.Contains(command, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("This link can only identify the adapter.");
            }
        }
        // ATRV is answered by a commercial adapter itself and puts nothing on the car's network, so a link that reads may ask it.
        else if (approved && ElmOperationPolicy.IsAdapterCheckOnly(operation!)
            && !(genericAdapter && operation == ElmOperationPolicy.AtReadVoltage))
        {
            throw new InvalidOperationException("This command is used only to check an adapter.");
        }

        // A generic adapter would search bus speeds on ATSP0, and does not know our reader's own commands.
        if (genericAdapter && approved
            && (operation == ElmOperationPolicy.AtAutoProtocol || ElmOperationPolicy.IsOwnReaderOnly(operation!)))
        {
            throw new InvalidOperationException("This command is not used with a commercial adapter.");
        }

        if (!genericAdapter && approved && ElmOperationPolicy.IsCommercialAdapterOnly(operation!))
        {
            throw new InvalidOperationException("This command is used only with a commercial adapter.");
        }

        if (clock() >= deadline)
        {
            throw new IOException("The permitted connection time has ended.");
        }

        return Encoding.ASCII.GetBytes(commandWithTerminator);
    }
}
