using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;

[assembly: InternalsVisibleTo("OpenVehicleLab.Core.Tests")]

namespace OpenVehicleLab.Core.Diagnostics;

/// <summary>
/// Cross-process serialized, size-bounded, atomic read-modify-write helper for local JSON sidecar files.
/// </summary>
/// <remarks>
/// <para>
/// Concurrency model: readers and writers acquire an exclusive OS handle on the sibling lock file
/// (<c>&lt;targetPath&gt;.lock</c>) opened with <see cref="FileMode.OpenOrCreate"/>,
/// <see cref="FileAccess.ReadWrite"/>, and <see cref="FileShare.None"/>. The lock file is intentionally
/// never deleted or recreated during lock release so every contending process operates on the same
/// underlying filesystem identity and the OS releases the lock automatically on abnormal process exit.
/// </para>
/// <para>
/// Fairness: callers in one process take turns in arrival order (<see cref="InProcessFileTurnQueue"/>) and only the
/// caller whose turn it is polls the OS lock. Between processes the lock is polled and has no order, so a process that
/// updates without pause can still delay another one. <see cref="LocalJsonStoreOptions.LockTimeout"/> limits both waits together.
/// </para>
/// <para>
/// Windows/NTFS and cooperative-locking assumptions:
/// <list type="bullet">
/// <item><description>Locking is cooperative across processes using <see cref="AtomicLockedJsonFile"/> (or honouring the <c>.lock</c> file); uncoordinated external processes mutating the target file directly bypass the lock, though atomic replacement still prevents torn writes.</description></item>
/// <item><description>Paths are canonicalized with <see cref="Path.GetFullPath(string)"/>, assuming callers address the same file consistently. On Windows/NTFS, distinct path aliases (hard links, junctions, UNC vs. mapped drives, 8.3 short names, or differing case on case-sensitive directories) can map to distinct <c>.lock</c> strings or targets.</description></item>
/// <item><description>If <see cref="TargetPath"/> is a symbolic link/reparse point, <see cref="File.Move(string, string, bool)"/> replaces the link entry at <see cref="TargetPath"/> in the same directory rather than writing through to a remote link target, and <see cref="LockPath"/> is placed alongside <see cref="TargetPath"/>.</description></item>
/// </list>
/// </para>
/// </remarks>
public sealed class AtomicLockedJsonFile
{
    private const int StreamBufferSize = 16 * 1024;
    private const int WinErrorSharingViolation = unchecked((int)0x80070020);
    private const int WinErrorLockViolation = unchecked((int)0x80070021);

    internal const string StageBeforeTempCreate = "before-temp-create";
    internal const string StageBeforeTempWrite = "before-temp-write";
    internal const string StageBeforeFlush = "before-flush";
    internal const string StageBeforeMove = "before-move";

    public AtomicLockedJsonFile(string targetPath, LocalJsonStoreOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(targetPath);
        TargetPath = Path.GetFullPath(targetPath);
        LockPath = TargetPath + ".lock";
        Options = options ?? LocalJsonStoreOptions.Default;
    }

    public string TargetPath { get; }

    public string LockPath { get; }

    public LocalJsonStoreOptions Options { get; }

    internal Action<string, string>? WriteStageHook { get; set; }

    public T Read<T>(
        Func<T> defaultFactory,
        Func<T, string?>? validate = null,
        JsonSerializerOptions? serializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(defaultFactory);

        using HeldLock heldLock = AcquireExclusiveLock(cancellationToken);
        ThrowIfCancelled("read", cancellationToken);
        return ReadAndValidateLocked(defaultFactory, validate, serializerOptions, cancellationToken);
    }

    public T Update<T>(
        Func<T> defaultFactory,
        Func<T, (T NextState, bool ShouldWrite)> mutate,
        Func<T, string?>? validate = null,
        JsonSerializerOptions? serializerOptions = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(defaultFactory);
        ArgumentNullException.ThrowIfNull(mutate);

        using HeldLock heldLock = AcquireExclusiveLock(cancellationToken);
        ThrowIfCancelled("update", cancellationToken);

        T current = ReadAndValidateLocked(defaultFactory, validate, serializerOptions, cancellationToken);
        ThrowIfCancelled("mutate", cancellationToken);

        (T nextState, bool shouldWrite) = mutate(current);
        if (!shouldWrite)
        {
            return nextState;
        }

        if (nextState is null)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.InvalidContent,
                TargetPath,
                $"Cannot persist null content to local JSON store '{TargetPath}'.");
        }

        if (validate is not null)
        {
            string? nextError = validate(nextState);
            if (!string.IsNullOrEmpty(nextError))
            {
                throw new LocalContextStorageException(
                    LocalContextStorageErrorKind.InvalidContent,
                    TargetPath,
                    nextError);
            }
        }

        byte[] utf8Bytes = JsonSerializer.SerializeToUtf8Bytes(nextState, serializerOptions);
        WriteAtomicallyLocked(utf8Bytes, cancellationToken);
        return nextState;
    }

    private HeldLock AcquireExclusiveLock(CancellationToken cancellationToken)
    {
        ThrowIfCancelled("acquire lock", cancellationToken);

        long startTicks = Stopwatch.GetTimestamp();
        WaitForTurn(cancellationToken);
        try
        {
            EnsureDirectoryExists(LockPath);
            return new HeldLock(PollForLockStream(startTicks, cancellationToken), LockPath);
        }
        catch
        {
            InProcessFileTurnQueue.Leave(LockPath);
            throw;
        }
    }

    private void WaitForTurn(CancellationToken cancellationToken)
    {
        try
        {
            if (!InProcessFileTurnQueue.TryEnter(LockPath, Options.LockTimeout, cancellationToken))
            {
                throw CreateLockTimeoutException();
            }
        }
        catch (OperationCanceledException ex)
        {
            throw CreateLockWaitCancelledException(ex);
        }
    }

    private FileStream PollForLockStream(long startTicks, CancellationToken cancellationToken)
    {
        ManualResetEventSlim? waitGate = null;
        try
        {
            while (true)
            {
                ThrowIfCancelled("acquire lock", cancellationToken);

                if (TryOpenLockStream(out FileStream? lockStream))
                {
                    return lockStream!;
                }

                TimeSpan remaining = Options.LockTimeout - Stopwatch.GetElapsedTime(startTicks);
                if (remaining <= TimeSpan.Zero)
                {
                    throw CreateLockTimeoutException();
                }

                TimeSpan waitDuration = remaining < Options.LockPollInterval
                    ? remaining
                    : Options.LockPollInterval;

                waitGate ??= new ManualResetEventSlim(initialState: false, spinCount: 0);
                try
                {
                    waitGate.Wait(waitDuration, cancellationToken);
                }
                catch (OperationCanceledException ex)
                {
                    throw CreateLockWaitCancelledException(ex);
                }
            }
        }
        finally
        {
            waitGate?.Dispose();
        }
    }

    private LocalContextStorageException CreateLockTimeoutException() =>
        new(
            LocalContextStorageErrorKind.LockTimeout,
            TargetPath,
            $"Timed out after {Options.LockTimeout.TotalMilliseconds:0} ms waiting for exclusive lock '{LockPath}'.");

    private LocalContextStorageException CreateLockWaitCancelledException(OperationCanceledException cause) =>
        new(
            LocalContextStorageErrorKind.Cancelled,
            TargetPath,
            $"Operation 'wait for lock' on '{TargetPath}' was cancelled.",
            cause);

    private bool TryOpenLockStream(out FileStream? lockStream)
    {
        try
        {
            lockStream = new FileStream(
                LockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
            return true;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.PermissionDenied,
                TargetPath,
                $"Permission denied acquiring exclusive lock '{LockPath}': {ex.Message}",
                ex);
        }
        catch (IOException ex) when (IsSharingOrLockViolation(ex))
        {
            lockStream = null;
            return false;
        }
        catch (IOException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.IoFailure,
                TargetPath,
                $"I/O failure acquiring exclusive lock '{LockPath}': {ex.Message}",
                ex);
        }
    }

    private void EnsureDirectoryExists(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(dir);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.PermissionDenied,
                TargetPath,
                $"Permission denied creating directory '{dir}': {ex.Message}",
                ex);
        }
        catch (IOException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.IoFailure,
                TargetPath,
                $"I/O failure creating directory '{dir}': {ex.Message}",
                ex);
        }
    }

    private T ReadAndValidateLocked<T>(
        Func<T> defaultFactory,
        Func<T, string?>? validate,
        JsonSerializerOptions? serializerOptions,
        CancellationToken cancellationToken)
    {
        FileStream? stream = null;
        try
        {
            stream = new FileStream(
                TargetPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: StreamBufferSize,
                FileOptions.SequentialScan);
        }
        catch (FileNotFoundException)
        {
            return defaultFactory();
        }
        catch (DirectoryNotFoundException)
        {
            return defaultFactory();
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.PermissionDenied,
                TargetPath,
                $"Permission denied reading '{TargetPath}': {ex.Message}",
                ex);
        }
        catch (IOException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.IoFailure,
                TargetPath,
                $"I/O failure opening '{TargetPath}' for reading: {ex.Message}",
                ex);
        }

        using (stream)
        {
            int maxBytes = Options.MaxReadBytes;
            int initialCapacity = stream.CanSeek && stream.Length > 0 && stream.Length <= maxBytes
                ? (int)stream.Length
                : Math.Min(maxBytes, 4096);

            using var buffer = new MemoryStream(initialCapacity);
            byte[] chunk = ArrayPool<byte>.Shared.Rent(StreamBufferSize);
            try
            {
                int totalRead = 0;
                while (true)
                {
                    ThrowIfCancelled("read", cancellationToken);
                    int remainingAllowedPlusOne = (maxBytes - totalRead) + 1;
                    int toRead = Math.Min(chunk.Length, remainingAllowedPlusOne);
                    int read = stream.Read(chunk, 0, toRead);
                    if (read == 0)
                    {
                        break;
                    }

                    totalRead += read;
                    if (totalRead > maxBytes)
                    {
                        throw new LocalContextStorageException(
                            LocalContextStorageErrorKind.FileTooLarge,
                            TargetPath,
                            $"Local JSON store '{TargetPath}' exceeds the maximum allowed size of {maxBytes} bytes.");
                    }

                    buffer.Write(chunk, 0, read);
                }
            }
            catch (LocalContextStorageException)
            {
                throw;
            }
            catch (IOException ex)
            {
                throw new LocalContextStorageException(
                    LocalContextStorageErrorKind.IoFailure,
                    TargetPath,
                    $"I/O failure reading '{TargetPath}': {ex.Message}",
                    ex);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(chunk);
            }

            ReadOnlySpan<byte> rawBytes = buffer.TryGetBuffer(out ArraySegment<byte> segment)
                ? segment.AsSpan()
                : buffer.ToArray();

            ReadOnlySpan<byte> utf8 = TrimUtf8Bom(rawBytes);
            if (IsJsonWhitespaceOnly(utf8))
            {
                return defaultFactory();
            }

            T? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<T>(utf8, serializerOptions);
            }
            catch (JsonException ex)
            {
                throw new LocalContextStorageException(
                    LocalContextStorageErrorKind.MalformedJson,
                    TargetPath,
                    $"Local JSON store '{TargetPath}' contains malformed JSON: {ex.Message}",
                    ex);
            }

            if (parsed is null)
            {
                throw new LocalContextStorageException(
                    LocalContextStorageErrorKind.InvalidContent,
                    TargetPath,
                    $"Local JSON store '{TargetPath}' deserialized to null, which is not valid content.");
            }

            if (validate is not null)
            {
                string? validationError = validate(parsed);
                if (!string.IsNullOrEmpty(validationError))
                {
                    throw new LocalContextStorageException(
                        LocalContextStorageErrorKind.InvalidContent,
                        TargetPath,
                        validationError);
                }
            }

            return parsed;
        }
    }

    private void WriteAtomicallyLocked(byte[] utf8Bytes, CancellationToken cancellationToken)
    {
        EnsureDirectoryExists(TargetPath);

        string tempPath = $"{TargetPath}.{Guid.NewGuid():N}.tmp";
        bool movedToTarget = false;
        try
        {
            ThrowIfCancelled("stage write", cancellationToken);
            WriteStageHook?.Invoke(StageBeforeTempCreate, tempPath);

            using (var tempStream = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: StreamBufferSize,
                FileOptions.None))
            {
                WriteStageHook?.Invoke(StageBeforeTempWrite, tempPath);
                tempStream.Write(utf8Bytes);
                WriteStageHook?.Invoke(StageBeforeFlush, tempPath);
                tempStream.Flush(flushToDisk: true);
            }

            WriteStageHook?.Invoke(StageBeforeMove, tempPath);
            ThrowIfCancelled("replace target", cancellationToken);

            MoveOverTargetWithRetry(tempPath, cancellationToken);
            movedToTarget = true;
        }
        catch (LocalContextStorageException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.PermissionDenied,
                TargetPath,
                $"Permission denied writing '{TargetPath}': {ex.Message}",
                ex);
        }
        catch (IOException ex)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.IoFailure,
                TargetPath,
                $"I/O failure writing '{TargetPath}': {ex.Message}",
                ex);
        }
        finally
        {
            if (!movedToTarget)
            {
                TryDeleteOwnTempFile(tempPath);
            }
        }
    }

    private static void TryDeleteOwnTempFile(string tempPath)
    {
        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of our own unique staging file; never mask the primary storage failure.
        }
        catch (UnauthorizedAccessException)
        {
            // Best-effort cleanup of our own unique staging file; never mask the primary storage failure.
        }
    }

    /// <summary>
    /// Replaces the target with the staged file. Windows can transiently refuse the rename (access denied / sharing
    /// violation) while an external scanner or indexer holds a handle without delete sharing, so a short bounded retry
    /// runs while the exclusive lock is still held (review R-002). A missing file or directory is a real error and is not retried.
    /// </summary>
    private void MoveOverTargetWithRetry(string tempPath, CancellationToken cancellationToken)
    {
        const int MaxAttempts = 10;
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                File.Move(tempPath, TargetPath, overwrite: true);
                return;
            }
            catch (Exception ex) when (attempt < MaxAttempts
                && (ex is UnauthorizedAccessException || ex is IOException)
                && ex is not (FileNotFoundException or DirectoryNotFoundException))
            {
                // 10, 20, ... 90 ms: at most ~450 ms of waiting in total, far below the lock timeout.
                cancellationToken.WaitHandle.WaitOne(10 * attempt);
                ThrowIfCancelled("replace target", cancellationToken);
            }
        }
    }

    private void ThrowIfCancelled(string operation, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            throw new LocalContextStorageException(
                LocalContextStorageErrorKind.Cancelled,
                TargetPath,
                $"Operation '{operation}' on '{TargetPath}' was cancelled.",
                new OperationCanceledException(cancellationToken));
        }
    }

    private static bool IsSharingOrLockViolation(IOException ex)
    {
        if (ex.GetType() != typeof(IOException))
        {
            return false;
        }

        int hr = ex.HResult;
        return hr == WinErrorSharingViolation
            || hr == WinErrorLockViolation
            || hr == 11
            || hr == 35;
    }

    private static ReadOnlySpan<byte> TrimUtf8Bom(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return bytes[3..];
        }

        return bytes;
    }

    private static bool IsJsonWhitespaceOnly(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes)
        {
            if (b is not (byte)' ' and not (byte)'\t' and not (byte)'\n' and not (byte)'\r')
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Owns the OS lock handle and this process's turn; both end together, the handle first.</summary>
    private readonly struct HeldLock(FileStream lockStream, string lockPath) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                lockStream.Dispose();
            }
            finally
            {
                InProcessFileTurnQueue.Leave(lockPath);
            }
        }
    }
}
