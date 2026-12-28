namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Configuration governing cross-process lock timeouts, polling backoff, and bounded stream reading
/// for local JSON sidecar stores.
/// </summary>
public sealed class LocalJsonStoreOptions
{
    public const int DefaultMaxReadBytes = 4 * 1024 * 1024;
    public static readonly TimeSpan DefaultLockTimeout = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan DefaultLockPollInterval = TimeSpan.FromMilliseconds(15);

    public LocalJsonStoreOptions(
        TimeSpan? lockTimeout = null,
        TimeSpan? lockPollInterval = null,
        int maxReadBytes = DefaultMaxReadBytes)
    {
        TimeSpan effectiveTimeout = lockTimeout ?? DefaultLockTimeout;
        TimeSpan effectivePoll = lockPollInterval ?? DefaultLockPollInterval;

        if (effectiveTimeout < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lockTimeout),
                lockTimeout,
                "Lock timeout must be non-negative.");
        }

        if (effectivePoll <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(lockPollInterval),
                lockPollInterval,
                "Lock poll interval must be greater than zero.");
        }

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxReadBytes, 0);

        LockTimeout = effectiveTimeout;
        LockPollInterval = effectivePoll;
        MaxReadBytes = maxReadBytes;
    }

    public static LocalJsonStoreOptions Default { get; } = new();

    public TimeSpan LockTimeout { get; }

    public TimeSpan LockPollInterval { get; }

    public int MaxReadBytes { get; }
}
