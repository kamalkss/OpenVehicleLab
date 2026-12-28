using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The real simulator link, but the firmware reports another read-table checksum.</summary>
internal sealed class OtherTableTransport(IElmTextTransport inner, string checksum) : IElmTextTransport
{
    private readonly string _ours = CarReadTable.Checksum.ToString("X8", System.Globalization.CultureInfo.InvariantCulture);

    public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken) =>
        inner.WriteCommandAsync(commandWithTerminator, cancellationToken);

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        // Whole replies only, so the checksum is never split over two reads.
        string text = string.Empty;
        while (!text.EndsWith('>'))
        {
            if (await inner.ReadChunkAsync(cancellationToken) is not { } chunk)
            {
                return text.Length == 0 ? null : text;
            }

            text += chunk;
        }

        return text.Replace(_ours, checksum, StringComparison.Ordinal);
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
