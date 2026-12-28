namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Minimal single-owner chunked text transport boundary for ELM/STN adapters and scripted simulations.
/// </summary>
public interface IElmTextTransport : IAsyncDisposable
{
    ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken);

    /// <summary>Reads the next character chunk, or null if the underlying stream hit EOF.</summary>
    ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken);
}
