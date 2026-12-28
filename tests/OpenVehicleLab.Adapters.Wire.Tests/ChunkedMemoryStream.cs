namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>
/// Deterministic readable test stream supporting short/chunked reads, simulated mid-stream
/// read failures, simulated disposal failures, and observable read/disposal tracking.
/// </summary>
internal sealed class ChunkedMemoryStream : Stream
{
    private readonly byte[] _data;
    private readonly int _maxBytesPerRead;
    private readonly int? _failAtOffset;
    private readonly bool _throwOnDispose;
    private readonly Action<int>? _onReadCall;
    private int _position;

    public ChunkedMemoryStream(
        byte[] data,
        int maxBytesPerRead = 4096,
        int? failAtOffset = null,
        bool throwOnDispose = false,
        Action<int>? onReadCall = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytesPerRead);

        _data = data;
        _maxBytesPerRead = maxBytesPerRead;
        _failAtOffset = failAtOffset;
        _throwOnDispose = throwOnDispose;
        _onReadCall = onReadCall;
    }

    public int ReadCallCount { get; private set; }
    public bool IsDisposed { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _position;
        set => throw new NotSupportedException();
    }

    public override ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        ReadCallCount++;
        _onReadCall?.Invoke(ReadCallCount);
        cancellationToken.ThrowIfCancellationRequested();

        if (_failAtOffset.HasValue && _position >= _failAtOffset.Value)
        {
            throw new IOException($"Simulated stream read failure at offset {_position}.");
        }

        int remaining = _data.Length - _position;
        if (remaining <= 0)
        {
            return ValueTask.FromResult(0);
        }

        int toCopy = Math.Min(Math.Min(remaining, _maxBytesPerRead), buffer.Length);
        _data.AsSpan(_position, toCopy).CopyTo(buffer.Span);
        _position += toCopy;
        return ValueTask.FromResult(toCopy);
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override async ValueTask DisposeAsync()
    {
        IsDisposed = true;
        await base.DisposeAsync().ConfigureAwait(false);
        if (_throwOnDispose)
        {
            throw new IOException("Simulated stream disposal failure.");
        }
    }

    protected override void Dispose(bool disposing)
    {
        IsDisposed = true;
        if (disposing && _throwOnDispose)
        {
            throw new IOException("Simulated stream disposal failure.");
        }

        base.Dispose(disposing);
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
