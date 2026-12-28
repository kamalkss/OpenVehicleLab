namespace OpenVehicleLab.Adapters.Wire;

/// <summary>Signals when the recorder has initiated its first transport read and counts host-delivered bytes.</summary>
internal sealed class ReadSignalingStream(Stream inner, TaskCompletionSource firstReadStarted) : Stream
{
    private long _bytesRead;
    public long BytesRead => Interlocked.Read(ref _bytesRead);
    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count)
    {
        // Synchronous Read blocks the calling thread until bytes arrive, so readiness must be signaled first.
        firstReadStarted.TrySetResult();
        int read = inner.Read(buffer, offset, count);
        Interlocked.Add(ref _bytesRead, read);
        return read;
    }

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ValueTask<int> read = inner.ReadAsync(buffer, cancellationToken);
        if (read.IsCompletedSuccessfully)
        {
            int count = read.Result;
            if (count > 0)
            {
                firstReadStarted.TrySetResult();
            }

            Interlocked.Add(ref _bytesRead, count);
            return ValueTask.FromResult(count);
        }

        if (!read.IsFaulted && !read.IsCanceled)
        {
            firstReadStarted.TrySetResult();
        }

        return CountAsync(read);
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        Task<int> read = inner.ReadAsync(buffer, offset, count, cancellationToken);
        if (read.IsCompletedSuccessfully)
        {
            int bytes = read.Result;
            if (bytes > 0)
            {
                firstReadStarted.TrySetResult();
            }

            Interlocked.Add(ref _bytesRead, bytes);
            return Task.FromResult(bytes);
        }

        if (!read.IsFaulted && !read.IsCanceled)
        {
            firstReadStarted.TrySetResult();
        }

        return CountAsync(read);
    }

    private async ValueTask<int> CountAsync(ValueTask<int> read)
    {
        int count = await read.ConfigureAwait(false);
        Interlocked.Add(ref _bytesRead, count);
        return count;
    }

    private async Task<int> CountAsync(Task<int> read)
    {
        int count = await read.ConfigureAwait(false);
        Interlocked.Add(ref _bytesRead, count);
        return count;
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
