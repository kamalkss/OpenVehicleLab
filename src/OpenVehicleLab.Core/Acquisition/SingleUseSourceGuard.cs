using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Core.Acquisition;

/// <summary>
/// Atomic single-consumption and disposal guard for IObservationSource implementations.
/// Enforces single ownership at enumeration start, never allows re-arm, and supports idempotent disposal.
/// </summary>
public sealed class SingleUseSourceGuard
{
    private const int StateCreated = 0;
    private const int StateEnumerating = 1;
    private const int StateDisposed = 2;
    private int _state = StateCreated;
    public bool IsDisposed => Volatile.Read(ref _state) == StateDisposed;

    public void AcquireForEnumeration()
    {
        int previous = Interlocked.CompareExchange(ref _state, StateEnumerating, StateCreated);
        if (previous == StateDisposed)
        {
            throw new ObjectDisposedException(
                nameof(IObservationSource),
                "Cannot enumerate a disposed observation source."
            );
        }

        if (previous != StateCreated)
        {
            throw new InvalidOperationException(
                "IObservationSource is single-use and has already been enumerated."
            );
        }
    }

    public bool MarkDisposed() => Interlocked.Exchange(ref _state, StateDisposed) != StateDisposed;

    public void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(IsDisposed, nameof(IObservationSource));
}
