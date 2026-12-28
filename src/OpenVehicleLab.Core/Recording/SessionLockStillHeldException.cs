namespace OpenVehicleLab.Core.Recording;

/// <summary>
/// A session writer did not stop within its own limit and still owns the exclusive session lock.
/// <see cref="Released"/> completes once the writer has let go of the lock.
/// </summary>
public sealed class SessionLockStillHeldException(string message, Task released) : TimeoutException(message)
{
    public Task Released { get; } = released;
}
