namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>Result of reading one prompt-delimited ELM/STN reply frame.</summary>
public sealed record ElmFrameReadResult(bool PromptReceived, string Text, string? Error);

/// <summary>
/// Prompt-delimited frame reader with a persistent buffer. One instance must be bound to one transport connection.
/// Bytes that arrive after a prompt '&gt;' (a second reply in the same chunk, or the start of the next reply)
/// are retained and returned by the next <see cref="ReadFrameAsync"/> call instead of being discarded (N1).
/// </summary>
public sealed class ElmFrameReader
{
    private string _pending = string.Empty;

    /// <summary>Unconsumed text carried over after the last prompt. Exposed for tests and diagnostics.</summary>
    public string PendingText => _pending;

    public async Task<ElmFrameReadResult> ReadFrameAsync(IElmTextTransport transport, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int promptIdx = _pending.IndexOf('>', StringComparison.Ordinal);
            if (promptIdx >= 0)
            {
                string body = _pending[..promptIdx];
                _pending = _pending[(promptIdx + 1)..];
                return new ElmFrameReadResult(true, body, null);
            }

            string? chunk = await transport.ReadChunkAsync(cancellationToken).ConfigureAwait(false);
            if (chunk is null)
            {
                string partial = _pending;
                _pending = string.Empty;
                return new ElmFrameReadResult(false, partial, "Adapter transport reached EOF before prompt '>' was received.");
            }

            if (_pending.Length + chunk.Length > ElmResponseParser.MaxResponseChars)
            {
                string partial = _pending;
                _pending = string.Empty;
                return new ElmFrameReadResult(
                    false,
                    partial,
                    $"Adapter response exceeded bounded limit ({ElmResponseParser.MaxResponseChars} chars) without prompt '>'.");
            }

            _pending += chunk;
        }
    }
}
