using System.Threading.Channels;
using OpenVehicleLab.Core.Assembly;

namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// Bounded asynchronous ingress enforcing BOTH item count and payload byte budgets.
/// Bytes remain accounted while queued AND while retained in writer batches until explicitly released.
/// Writer faults promptly unblock waiting producers.
/// </summary>
internal sealed class BoundedEvidenceIngress : IDisposable
{
    private readonly Channel<AdmittedItem> _channel;
    private readonly long _maxBytes;
    private readonly object _budgetLock = new();
    private readonly Queue<TaskCompletionSource> _byteWaiters = new();
    private long _reservedBytes;
    private Exception? _writerFault;
    private bool _completed;

    public BoundedEvidenceIngress(int maxItems, long maxBytes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxItems, 0);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxBytes, 0);
        _maxBytes = maxBytes;
        _channel = Channel.CreateBounded<AdmittedItem>(
            new BoundedChannelOptions(maxItems)
            {
                SingleReader = true,
                SingleWriter = true,
                FullMode = BoundedChannelFullMode.Wait,
            }
        );
    }

    public long ReservedBytes
    {
        get
        {
            lock (_budgetLock)
            {
                return _reservedBytes;
            }
        }
    }

    public ChannelReader<AdmittedItem> Reader => _channel.Reader;

    public async ValueTask EnqueueAsync(AdmittedItem item, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.ReservedBytes > _maxBytes)
        {
            throw new InvalidOperationException(
                $"Item size ({item.ReservedBytes} bytes) exceeds total ingress byte budget ({_maxBytes} bytes)."
            );
        }

        await ReserveBytesAsync(item.ReservedBytes, cancellationToken).ConfigureAwait(false);
        try
        {
            await _channel.Writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            ReleaseBytes(item.ReservedBytes);
            throw;
        }
    }

    public void ReleaseBytes(long bytes)
    {
        if (bytes <= 0)
        {
            return;
        }

        List<TaskCompletionSource>? toWake = null;
        lock (_budgetLock)
        {
            long next = checked(_reservedBytes - bytes);
            if (next < 0)
            {
                throw new InvalidOperationException(
                    $"Ingress byte accounting underflow: attempted to release {bytes} bytes when only {_reservedBytes} bytes were reserved."
                );
            }

            _reservedBytes = next;
            if (_byteWaiters.Count > 0)
            {
                toWake = new List<TaskCompletionSource>(_byteWaiters.Count);
                while (_byteWaiters.Count > 0)
                {
                    toWake.Add(_byteWaiters.Dequeue());
                }
            }
        }

        if (toWake is not null)
        {
            foreach (TaskCompletionSource waiter in toWake)
            {
                waiter.TrySetResult();
            }
        }
    }

    public void CompleteWriter()
    {
        List<TaskCompletionSource>? toWake = null;
        lock (_budgetLock)
        {
            _completed = true;
            if (_byteWaiters.Count > 0)
            {
                toWake = new List<TaskCompletionSource>(_byteWaiters.Count);
                while (_byteWaiters.Count > 0)
                {
                    toWake.Add(_byteWaiters.Dequeue());
                }
            }
        }

        _channel.Writer.TryComplete();
        if (toWake is not null)
        {
            foreach (TaskCompletionSource waiter in toWake)
            {
                waiter.TrySetResult();
            }
        }
    }

    public void FaultConsumer(Exception fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        List<TaskCompletionSource>? toWake = null;
        lock (_budgetLock)
        {
            _writerFault ??= fault;
            _completed = true;
            if (_byteWaiters.Count > 0)
            {
                toWake = new List<TaskCompletionSource>(_byteWaiters.Count);
                while (_byteWaiters.Count > 0)
                {
                    toWake.Add(_byteWaiters.Dequeue());
                }
            }
        }

        _channel.Writer.TryComplete(fault);
        if (toWake is not null)
        {
            foreach (TaskCompletionSource waiter in toWake)
            {
                waiter.TrySetException(fault);
            }
        }
    }

    private async ValueTask ReserveBytesAsync(long bytes, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TaskCompletionSource? waiter = null;
            lock (_budgetLock)
            {
                if (_writerFault is not null)
                {
                    throw new InvalidOperationException("Recording writer faulted.", _writerFault);
                }

                if (_completed)
                {
                    throw new ChannelClosedException("Recording ingress is closed.");
                }

                if (checked(_reservedBytes + bytes) <= _maxBytes)
                {
                    _reservedBytes = checked(_reservedBytes + bytes);
                    return;
                }

                waiter = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously
                );
                _byteWaiters.Enqueue(waiter);
            }

            using CancellationTokenRegistration reg = cancellationToken.Register(
                static s =>
                {
                    ((TaskCompletionSource)s!).TrySetCanceled();
                },
                waiter
            );
            await waiter.Task.ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        CompleteWriter();
    }
}
