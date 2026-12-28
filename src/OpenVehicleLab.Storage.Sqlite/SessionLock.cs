namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// OS-backed cross-process exclusive session lock held for the lifetime of a writer or recovery operation.
/// Never unlinks the lock file while held; automatically released by the OS on process termination.
/// </summary>
internal sealed class SessionLock : IDisposable
{
    private readonly FileStream _stream;
    private bool _disposed;

    private SessionLock(FileStream stream, string path)
    {
        _stream = stream;
        LockPath = path;
    }

    public string LockPath { get; }

    public static bool TryAcquire(string lockPath, out SessionLock? acquired)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lockPath);
        string? parent = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        try
        {
            // FileShare.None acquires an exclusive OS handle/lock on both Windows and Linux (.NET 6+ flock).
            var stream = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None
            );
            acquired = new SessionLock(stream, lockPath);
            return true;
        }
        catch (IOException)
        {
            acquired = null;
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stream.Dispose();
    }
}
