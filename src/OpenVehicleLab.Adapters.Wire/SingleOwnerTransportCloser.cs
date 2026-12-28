using System.Runtime.ExceptionServices;

namespace OpenVehicleLab.Adapters.Wire;

/// <summary>
/// Ensures a borrowed transport close action runs at most once across cancellation callbacks,
/// workflow error cleanup, and outer owner disposal, while preserving the first close failure.
/// </summary>
public sealed class SingleOwnerTransportCloser
{
    private readonly Lock _gate = new();
    private readonly Action _closeAction;
    private bool _closed;
    private Exception? _closeException;

    public SingleOwnerTransportCloser(Action closeAction)
    {
        ArgumentNullException.ThrowIfNull(closeAction);
        _closeAction = closeAction;
    }

    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    public Exception? RecordedException
    {
        get
        {
            lock (_gate)
            {
                return _closeException;
            }
        }
    }

    public void Close()
    {
        Exception? failure = CloseCore();
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    public void CloseSuppressingExceptions() => _ = CloseCore();

    private Exception? CloseCore()
    {
        lock (_gate)
        {
            if (!_closed)
            {
                _closed = true;
                try
                {
                    _closeAction();
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _closeException = ex;
                }
            }

            return _closeException;
        }
    }
}
