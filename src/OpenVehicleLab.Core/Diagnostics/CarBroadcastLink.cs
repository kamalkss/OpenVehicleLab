using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Channels;

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// The link to our own car reader (CAR-27). It takes whole broadcast lines out of the text before the reply parser sees
/// it, so replies are read exactly as they are without broadcasts. While recording it reads all the time, because
/// broadcasts also arrive between two questions. Both queues have a fixed size. A frame that does not fit is counted.
/// </summary>
public sealed class CarBroadcastLink : IElmTextTransport
{
    /// <summary>
    /// About 4 seconds of a full 500 kbit/s bus. A frame has at most 8 data bytes, so the queue holds at most 128 KiB
    /// of them and takes well under 1 MiB in all.
    /// </summary>
    public const int MaxQueuedFrames = 16_384;

    private const int MaxQueuedReplyChunks = 256;
    private const int MaxLineLength = 64;

    private readonly IElmTextTransport _inner;
    private readonly CancellationTokenSource _closing = new();
    private readonly Channel<string> _replies = Channel.CreateBounded<string>(
        new BoundedChannelOptions(MaxQueuedReplyChunks) { SingleReader = false, SingleWriter = true });

    // Splitter. Used by one reader at a time: the caller before the first capture, the pump afterwards.
    private readonly char[] _line = new char[MaxLineLength];
    private int _lineLength;
    private Place _place = Place.LineStart;

    private readonly object _gate = new();
    private readonly Queue<CarBroadcastItem> _items = new();
    private bool _capturing;
    private bool _ended;
    private long _lines;
    private long _lastMilliseconds;
    private long _readerLostTotal;
    // Losses that found the queue full. They are entered, in this order, as soon as there is room.
    private long _pendingDropped;
    private long _pendingReaderLost;
    private bool _pendingDamaged;
    private bool _pendingRestart;
    private bool _pendingMismatch;
    private TaskCompletionSource? _waiter;
    private readonly TaskCompletionSource _never = new();
    private Task? _pump;
    private bool _pumpStopped;
    private bool _disposed;

    internal CarBroadcastLink(IElmTextTransport inner) => _inner = inner;

    private enum Place
    {
        LineStart,
        AfterB,
        Reply,
        Broadcast,
    }

    internal int PeakQueued { get; private set; }

    /// <summary>True once the reader said it stopped passing on frames.</summary>
    internal bool HasEnded
    {
        get
        {
            lock (_gate)
            {
                return _ended;
            }
        }
    }

    public ValueTask WriteCommandAsync(string commandWithTerminator, CancellationToken cancellationToken) =>
        _inner.WriteCommandAsync(commandWithTerminator, cancellationToken);

    /// <summary>The next piece of reply text. Broadcast lines are never part of it.</summary>
    public async ValueTask<string?> ReadChunkAsync(CancellationToken cancellationToken)
    {
        if (_pump is not null)
        {
            try
            {
                return await _replies.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException ex)
            {
                if (ex.InnerException is not null)
                {
                    ExceptionDispatchInfo.Throw(ex.InnerException);
                }

                return null;
            }
        }

        while (true)
        {
            string? chunk = await _inner.ReadChunkAsync(cancellationToken).ConfigureAwait(false);
            if (chunk is null)
            {
                return null;
            }

            string reply = TakeReplyText(chunk);
            if (reply.Length > 0)
            {
                return reply;
            }
        }
    }

    /// <summary>Starts keeping broadcasts. Call it only between two questions, just before switching them on.</summary>
    internal void BeginCapture()
    {
        lock (_gate)
        {
            _items.Clear();
            _capturing = true;
            _ended = false;
            _lines = 0;
            _pendingDropped = _pendingReaderLost = 0;
            _pendingDamaged = _pendingRestart = _pendingMismatch = false;
            PeakQueued = 0;
        }

        _pump ??= Task.Run(PumpAsync);
    }

    internal bool TryRead(out CarBroadcastItem item)
    {
        lock (_gate)
        {
            if (_items.Count == 0)
            {
                EnterPendingLosses();
            }

            return _items.TryDequeue(out item);
        }
    }

    /// <summary>Ends when there is something to read or the link stopped. It may also end early.</summary>
    internal Task WaitAsync()
    {
        lock (_gate)
        {
            if (_items.Count > 0 || HasPendingLosses)
            {
                return Task.CompletedTask;
            }

            if (_pumpStopped)
            {
                // Nothing more will come. The caller's own work ends by itself, because its reads fail now.
                return _never.Task;
            }

            return (_waiter ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await _closing.CancelAsync().ConfigureAwait(false);
        try
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            if (_pump is not null)
            {
                await _pump.ConfigureAwait(false);  // Never fails, and its read was just cancelled.
            }

            _closing.Dispose();
        }
    }

    private bool HasPendingLosses =>
        _pendingDropped > 0 || _pendingReaderLost > 0 || _pendingDamaged || _pendingRestart || _pendingMismatch;

    private async Task PumpAsync()
    {
        Exception? reason = null;
        try
        {
            while (await _inner.ReadChunkAsync(_closing.Token).ConfigureAwait(false) is { } chunk)
            {
                string reply = TakeReplyText(chunk);
                if (reply.Length > 0 && !_replies.Writer.TryWrite(reply))
                {
                    throw new IOException("The car reader sent far more reply text than was asked for.");
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            reason = ex is OperationCanceledException ? new ObjectDisposedException(nameof(CarBroadcastLink)) : ex;
        }

        lock (_gate)
        {
            _pumpStopped = true;
            Signal();
        }

        _replies.Writer.TryComplete(reason);
    }

    /// <summary>
    /// Splits one piece of text. A reply line never starts with "B" and a space: with headers on it starts with a 3 or 8
    /// digit identifier, and the reader's few words are longer.
    /// </summary>
    private string TakeReplyText(string chunk)
    {
        StringBuilder? replies = null;
        ReadOnlySpan<char> rest = chunk;
        while (!rest.IsEmpty)
        {
            switch (_place)
            {
                case Place.LineStart when rest[0] == 'B':
                    _place = Place.AfterB;
                    rest = rest[1..];
                    break;

                case Place.AfterB when rest[0] == ' ':
                    _place = Place.Broadcast;
                    _line[0] = 'B';
                    _line[1] = ' ';
                    _lineLength = 2;
                    rest = rest[1..];
                    break;

                case Place.AfterB:
                    (replies ??= new StringBuilder(chunk.Length + 1)).Append('B');
                    _place = Place.Reply;
                    break;

                case Place.LineStart:
                case Place.Reply:
                {
                    int end = rest.IndexOfAny('\r', '\n', '>');
                    int take = end < 0 ? rest.Length : end + 1;
                    (replies ??= new StringBuilder(chunk.Length)).Append(rest[..take]);
                    _place = end < 0 ? Place.Reply : Place.LineStart;
                    rest = rest[take..];
                    break;
                }

                default:
                {
                    int end = rest.IndexOfAny('\r', '\n', '>');
                    ReadOnlySpan<char> part = end < 0 ? rest : rest[..end];
                    int room = Math.Min(part.Length, MaxLineLength - _lineLength);
                    part[..room].CopyTo(_line.AsSpan(_lineLength));
                    // One more than fits marks the line as too long without keeping it.
                    _lineLength = part.Length > room ? MaxLineLength : _lineLength + room;
                    if (end < 0)
                    {
                        return replies?.ToString() ?? string.Empty;
                    }

                    // The prompt is never part of a broadcast line. If a line end got lost, the prompt must still count.
                    FinishLine(complete: rest[end] == '\r' && _lineLength < MaxLineLength);
                    _place = Place.LineStart;
                    rest = rest[(rest[end] == '>' ? end : end + 1)..];
                    break;
                }
            }
        }

        return replies?.ToString() ?? string.Empty;
    }

    private void FinishLine(bool complete)
    {
        bool known = CarBroadcastItem.TryParse(_line.AsSpan(0, _lineLength), out CarBroadcastItem item) && complete;
        lock (_gate)
        {
            if (!_capturing)
            {
                return;  // Left over from before this recording.
            }

            // The board's clock never runs backwards, so such a line is damaged too.
            if (!known || item.Milliseconds < _lastMilliseconds)
            {
                item = new CarBroadcastItem(CarBroadcastItemKind.DamagedLine, _lastMilliseconds);
            }

            _lastMilliseconds = item.Milliseconds;
            Add(item);
            Signal();
        }
    }

    private void Add(CarBroadcastItem item)
    {
        bool room = _items.Count < MaxQueuedFrames;
        switch (item.Kind)
        {
            case CarBroadcastItemKind.Frame:
                _lines++;
                if (!room)
                {
                    _pendingDropped++;
                    return;
                }

                break;

            case CarBroadcastItemKind.DamagedLine:
                _lines++;
                if (!room)
                {
                    _pendingDamaged = true;
                    return;
                }

                break;

            case CarBroadcastItemKind.ReaderLost:
                long more = item.Count - _readerLostTotal;
                if (more <= 0)
                {
                    return;
                }

                _readerLostTotal = item.Count;
                item = item with { Count = more };
                if (!room)
                {
                    _pendingReaderLost += more;
                    return;
                }

                break;

            case CarBroadcastItemKind.ControllerRestart:
                if (!room)
                {
                    _pendingRestart = true;
                    return;
                }

                break;

            case CarBroadcastItemKind.End:
                _ended = true;
                _capturing = false;
                _pendingMismatch = item.Count != _lines;
                return;
        }

        EnterPendingLosses();
        _items.Enqueue(item);
        PeakQueued = Math.Max(PeakQueued, _items.Count);
    }

    private void EnterPendingLosses()
    {
        if (!HasPendingLosses)
        {
            return;
        }

        void Enter(CarBroadcastItemKind kind, long count = 0) => _items.Enqueue(new CarBroadcastItem(kind, _lastMilliseconds, Count: count));

        if (_pendingDropped > 0)
        {
            Enter(CarBroadcastItemKind.AppQueueFull, _pendingDropped);
        }

        if (_pendingReaderLost > 0)
        {
            Enter(CarBroadcastItemKind.ReaderLost, _pendingReaderLost);
        }

        if (_pendingDamaged)
        {
            Enter(CarBroadcastItemKind.DamagedLine);
        }

        if (_pendingRestart)
        {
            Enter(CarBroadcastItemKind.ControllerRestart);
        }

        if (_pendingMismatch)
        {
            Enter(CarBroadcastItemKind.CountMismatch);
        }

        _pendingDropped = _pendingReaderLost = 0;
        _pendingDamaged = _pendingRestart = _pendingMismatch = false;
    }

    private void Signal()
    {
        TaskCompletionSource? waiter = _waiter;
        _waiter = null;
        waiter?.TrySetResult();
    }
}
