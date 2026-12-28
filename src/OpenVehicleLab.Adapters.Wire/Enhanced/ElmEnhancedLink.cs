using System.Globalization;
using System.Text;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Adapters.Wire.Enhanced;

/// <summary>
/// One ELM adapter being pointed at one module at a time. It owns the transport. Any doubt about what the adapter was
/// told or what it said ends the link: it is never retried and never opened again.
/// </summary>
internal sealed class ElmEnhancedLink(IElmTextTransport transport, ElmEnhancedCommandGate gate, ElmEnhancedReadOptions options)
{
    private const int MaxReplyChars = 32 * 1024;

    private static readonly string[] SetupCommands = ["ATZ", "ATE0", "ATL0", "ATH1", "ATAL", "ATCAF1", "ATSTFF"];

    private EnhancedTarget? _target;
    private char _protocol;
    private bool _extended;

    public bool IsClosed { get; private set; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (string command in SetupCommands)
        {
            await SetAsync(command, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Points the adapter at a module. Nothing is sent when it already points there.</summary>
    public async Task SelectAsync(EnhancedTarget target, CancellationToken cancellationToken)
    {
        if (_target == target)
        {
            return;
        }

        _target = null;

        // Cleared first, so the gateway's extra byte can never be sent to another module.
        if (_extended)
        {
            await SetAsync("ATCEA", cancellationToken).ConfigureAwait(false);
            _extended = false;
        }

        string tx = target.TxCanId.ToUpperInvariant();
        bool wide = tx.Length == 8;
        bool fast = options.CanBaud == 500_000;
        char protocol = wide ? fast ? '7' : '9' : fast ? '6' : '8';
        if (protocol != _protocol)
        {
            await SetAsync($"ATSP{protocol}", cancellationToken).ConfigureAwait(false);
            if (wide)
            {
                await SetAsync("ATCP 18", cancellationToken).ConfigureAwait(false);
            }

            _protocol = protocol;
        }

        await SetAsync($"ATSH {(wide ? tx[2..] : tx)}", cancellationToken).ConfigureAwait(false);
        await SetAsync($"ATCRA {target.RxCanId.ToUpperInvariant()}", cancellationToken).ConfigureAwait(false);
        if (target.ExtendedAddress is { } address)
        {
            _extended = true;
            await SetAsync(string.Create(CultureInfo.InvariantCulture, $"ATCEA {address:X2}"), cancellationToken).ConfigureAwait(false);
        }

        _target = target;
    }

    /// <summary>Sends one command and returns all the adapter said up to its prompt.</summary>
    /// <exception cref="InvalidOperationException">The gate does not allow this command now.</exception>
    /// <exception cref="IOException">The link was lost, the prompt never came, or the permitted time has ended.</exception>
    public async Task<string> ExchangeAsync(string command, CancellationToken cancellationToken)
    {
        string line = command + "\r";
        gate.Encode(line);
        using var limited = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limited.CancelAfter(options.CommandTimeout);
        try
        {
            await transport.WriteCommandAsync(line, limited.Token).ConfigureAwait(false);
            var said = new StringBuilder();
            while (true)
            {
                string chunk = await transport.ReadChunkAsync(limited.Token).ConfigureAwait(false)
                    ?? throw new IOException("The adapter link ended.");
                said.Append(chunk);
                if (said.Length > MaxReplyChars)
                {
                    throw new IOException("The adapter sent more than one reply can hold.");
                }

                int prompt = chunk.IndexOf('>', StringComparison.Ordinal);
                if (prompt >= 0)
                {
                    return chunk.AsSpan(prompt + 1).Trim("\r\n\0 ").IsEmpty
                        ? said.ToString(0, said.Length - chunk.Length + prompt)
                        : throw new IOException("The adapter kept talking after its reply.");
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException("The adapter did not finish its reply in time.");
        }
    }

    public async ValueTask CloseAsync()
    {
        if (!IsClosed)
        {
            IsClosed = true;
            await transport.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>A setting the adapter did not take would leave it pointed somewhere else, so only "OK" goes on.</summary>
    private async Task SetAsync(string command, CancellationToken cancellationToken)
    {
        string said = await ExchangeAsync(command, cancellationToken).ConfigureAwait(false);
        string[] lines = said.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        bool taken = command == "ATZ" ? lines.Length > 0 && lines[^1] != "?" : lines is [.., "OK"];
        if (!taken)
        {
            throw new IOException($"The adapter did not take the setting {command}, so the connection was closed.");
        }
    }
}
