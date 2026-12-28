namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Deterministic scripted ELM/STN text transport for software-only simulation and tests.
/// Supports chunked delivery (even 1-character fragments and split prompts), command verification, and clean disposal.
/// </summary>
public sealed class ScriptedElmTransport : IElmTextTransport
{
    private readonly Func<string, int, string> _responder;
    private readonly int _chunkSize;
    private readonly TimeSpan _chunkDelay;
    private readonly Queue<string> _outboundChunks = new();
    private readonly object _queueLock = new();
    private readonly List<string> _writtenCommands = [];
    private int _commandCounter;
    private bool _disposed;

    public ScriptedElmTransport(
        Func<string, int, string> responder,
        int chunkSize = 7,
        TimeSpan? chunkDelay = null)
    {
        ArgumentNullException.ThrowIfNull(responder);
        if (chunkSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be at least 1.");
        }

        _responder = responder;
        _chunkSize = chunkSize;
        _chunkDelay = chunkDelay ?? TimeSpan.Zero;
    }

    public IReadOnlyList<string> WrittenCommands => _writtenCommands;
    public bool IsDisposed => _disposed;

    public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        string cmd = commandWithTerminator.Trim().TrimEnd('\r', '\n');
        if (!ElmOperationPolicy.TryGetApprovedByCommand(cmd, out _))
        {
            throw new InvalidOperationException($"Transport blocked unapproved command '{cmd}'.");
        }

        _writtenCommands.Add(cmd);
        int idx = Interlocked.Increment(ref _commandCounter);
        string fullReply = _responder(cmd, idx);

        for (int i = 0; i < fullReply.Length; i += _chunkSize)
        {
            int len = Math.Min(_chunkSize, fullReply.Length - i);
            lock (_queueLock)
            {
                _outboundChunks.Enqueue(fullReply.Substring(i, len));
            }
        }

        return ValueTask.CompletedTask;
    }

    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (_chunkDelay > TimeSpan.Zero)
        {
            await Task.Delay(_chunkDelay, cancellationToken).ConfigureAwait(false);
        }

        lock (_queueLock)
        {
            return _outboundChunks.TryDequeue(out string? chunk) ? chunk : null;
        }
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return ValueTask.CompletedTask;
    }
}
