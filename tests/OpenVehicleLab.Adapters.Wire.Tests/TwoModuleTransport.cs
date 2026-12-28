using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>Invented replies: engine and gearbox each send a long fault list, with their frames in turn.</summary>
internal sealed class TwoModuleTransport : IElmTextTransport
{
    private string _pending = string.Empty;

    public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        string command = commandWithTerminator.TrimEnd('\r');
        _pending = (command switch
        {
            "ATZ" => $"OVL-CAR-READER 1 TABLE {CarReadTable.Checksum:X8} ACTIVE 1 FLOW 1",
            "ATDPN" => "6",
            "0100" => "7E8 06 41 00 08 00 00 00",
            "0105" => "7E8 03 41 05 82",
            "03" => "7E8 10 0A 43 04 03 01 03 02\r7E9 10 0A 43 04 07 41 07 42\r7E9 21 07 43 07 44 00 00 00\r7E8 21 03 03 03 04 00 00 00",
            _ => command.StartsWith("AT", StringComparison.Ordinal) ? "OK" : "NO DATA",
        }) + "\r\r>";
        return ValueTask.CompletedTask;
    }

    public ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken) => ValueTask.FromResult<string?>(_pending);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
