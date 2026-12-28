namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Stream decorator that refuses all write and flush operations once <paramref name="writeGuardToken"/> is cancelled.
/// </summary>
public sealed class CancellationGuardedStream : Stream
{
    private readonly Stream _inner;
    private readonly CancellationToken _writeGuardToken;
    private readonly Lock _drainGate = new();
    private int _activeReadCount;
    private TaskCompletionSource? _readsDrainedTcs;

    public CancellationGuardedStream(Stream inner, CancellationToken writeGuardToken)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _writeGuardToken = writeGuardToken;
    }

    public int ActiveReadCount => Volatile.Read(ref _activeReadCount);

    public async Task<bool> WaitForReadsToDrainAsync(TimeSpan timeout)
    {
        Task? waitTask = null;
        lock (_drainGate)
        {
            if (Volatile.Read(ref _activeReadCount) == 0)
            {
                return true;
            }

            _readsDrainedTcs ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waitTask = _readsDrainedTcs.Task;
        }

        try
        {
            await waitTask.WaitAsync(timeout).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return Volatile.Read(ref _activeReadCount) == 0;
        }
    }

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => _inner.CanSeek;
    public override bool CanWrite => _inner.CanWrite;
    public override long Length => _inner.Length;
    public override long Position
    {
        get => _inner.Position;
        set => _inner.Position = value;
    }

    public override void Flush()
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        _inner.Flush();
    }

    public override async Task FlushAsync(CancellationToken cancellationToken)
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _writeGuardToken);
        await _inner.FlushAsync(linked.Token).ConfigureAwait(false);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        EnterRead();
        try
        {
            return _inner.Read(buffer, offset, count);
        }
        finally
        {
            ExitRead();
        }
    }

    public override int Read(Span<byte> buffer)
    {
        EnterRead();
        try
        {
            return _inner.Read(buffer);
        }
        finally
        {
            ExitRead();
        }
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        EnterRead();
        try
        {
            return await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitRead();
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        EnterRead();
        try
        {
            return await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ExitRead();
        }
    }

    private void EnterRead()
    {
        lock (_drainGate)
        {
            _activeReadCount++;
        }
    }

    private void ExitRead()
    {
        TaskCompletionSource? tcs = null;
        lock (_drainGate)
        {
            _activeReadCount--;
            if (_activeReadCount <= 0)
            {
                _activeReadCount = 0;
                tcs = _readsDrainedTcs;
                _readsDrainedTcs = null;
            }
        }

        tcs?.TrySetResult();
    }

    public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

    public override void SetLength(long value) => _inner.SetLength(value);

    public override void Write(byte[] buffer, int offset, int count)
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        _inner.Write(buffer, offset, count);
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        _inner.Write(buffer);
    }

    public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _writeGuardToken);
        await _inner.WriteAsync(buffer.AsMemory(offset, count), linked.Token).ConfigureAwait(false);
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        _writeGuardToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _writeGuardToken);
        await _inner.WriteAsync(buffer, linked.Token).ConfigureAwait(false);
    }
}
