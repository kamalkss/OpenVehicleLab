using System.Diagnostics;
using System.Text;

namespace OpenVehicleLab.TestSupport;

/// <summary>
/// Bounded child-process runner for interoperability tests.
/// Enforces an overall deadline covering stdin writing, stdout/stderr draining, and exit,
/// caps captured binary stdout and text stderr, and kills the entire process tree on timeout or overflow.
/// </summary>
internal static class BinaryProcessRunner
{
    public const int DefaultMaxStdoutBytes = 65_536;
    public const int DefaultMaxStderrBytes = 16_384;

    public static async Task<BinaryProcessResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        ReadOnlyMemory<byte> standardInput = default,
        int maxStdoutBytes = DefaultMaxStdoutBytes,
        int maxStderrBytes = DefaultMaxStderrBytes,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStdoutBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxStderrBytes);

        if (!File.Exists(fileName))
        {
            throw new FileNotFoundException($"Executable not found at '{fileName}'.", fileName);
        }

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(10);
        if (effectiveTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive.");
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        Stopwatch elapsed = Stopwatch.StartNew();

        using Process proc = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start process '{fileName}'.");

        bool stdoutLimitExceeded = false;
        Task<string> readStderrTask = Task.FromResult(string.Empty);
        try
        {
            Task writeStdinTask = WriteAndCloseStdinAsync(proc, standardInput, linkedCts.Token);
            Task<byte[]> readStdoutTask = ReadBoundedBytesAsync(
                proc.StandardOutput.BaseStream,
                maxStdoutBytes,
                "stdout",
                onLimitExceeded: () =>
                {
                    stdoutLimitExceeded = true;
                    try
                    {
                        KillProcessTree(proc);
                    }
                    catch (Exception ex)
                    {
                        linkedCts.Cancel();
                        throw new InvalidOperationException("Could not terminate child after stdout exceeded its cap.", ex);
                    }
                },
                linkedCts.Token);
            readStderrTask = ReadBoundedTextAsync(
                proc.StandardError.BaseStream,
                maxStderrBytes,
                linkedCts.Token);
            Task waitForExitTask = proc.WaitForExitAsync(linkedCts.Token);

            await Task.WhenAll(writeStdinTask, readStdoutTask, readStderrTask, waitForExitTask).ConfigureAwait(false);

            return new BinaryProcessResult(
                proc.ExitCode,
                await readStdoutTask.ConfigureAwait(false),
                await readStderrTask.ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            Exception? cleanupFailure = null;
            try
            {
                KillProcessTree(proc);
                using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                await proc.WaitForExitAsync(cleanupCts.Token).ConfigureAwait(false);
            }
            catch (Exception cleanupError)
            {
                cleanupFailure = cleanupError;
            }

            string stderr = await TryGetOutputAsync(readStderrTask).ConfigureAwait(false);
            elapsed.Stop();
            if (cleanupFailure is not null)
            {
                throw new InvalidOperationException(
                    $"Child-process cleanup failed after {elapsed.Elapsed.TotalMilliseconds:0} ms; parent exit could not be confirmed. " +
                    $"stderr: {stderr}",
                    new AggregateException(ex, cleanupFailure));
            }

            if (stdoutLimitExceeded)
            {
                throw new InvalidOperationException(
                    $"Process '{Path.GetFileName(fileName)}' stdout exceeded bounded limit of {maxStdoutBytes} bytes " +
                    $"after {elapsed.Elapsed.TotalMilliseconds:0} ms; child process exit was confirmed during cleanup. " +
                    $"stderr: {stderr}", ex);
            }

            if (ex is OperationCanceledException && timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"Process '{Path.GetFileName(fileName)} {string.Join(' ', arguments)}' exceeded overall timeout " +
                    $"of {effectiveTimeout.TotalMilliseconds:0} ms; elapsed {elapsed.Elapsed.TotalMilliseconds:0} ms; " +
                    "child process exit was confirmed during cleanup. " +
                    $"stderr: {stderr}", ex);
            }

            if (ex is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(
                    $"Process '{Path.GetFileName(fileName)}' was cancelled after {elapsed.Elapsed.TotalMilliseconds:0} ms; child exit was confirmed. stderr: {stderr}",
                    ex,
                    cancellationToken);
            }

            throw;
        }
    }

    private static async Task WriteAndCloseStdinAsync(
        Process proc,
        ReadOnlyMemory<byte> standardInput,
        CancellationToken cancellationToken)
    {
        try
        {
            if (!standardInput.IsEmpty)
            {
                await proc.StandardInput.BaseStream.WriteAsync(standardInput, cancellationToken).ConfigureAwait(false);
                await proc.StandardInput.BaseStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // Child process may exit early before consuming all stdin (e.g. non-zero exit).
        }
        finally
        {
            proc.StandardInput.Close();
        }
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(
        Stream stream,
        int maxBytes,
        string streamName,
        Action onLimitExceeded,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[4096];

        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (ms.Length + read > maxBytes)
            {
                onLimitExceeded();
                throw new InvalidOperationException(
                    $"Process {streamName} exceeded bounded limit of {maxBytes} bytes.");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static async Task<string> ReadBoundedTextAsync(
        Stream stream,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[1024];
        bool truncated = false;

        while (true)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            int remaining = maxBytes - (int)ms.Length;
            if (remaining > 0)
            {
                int toWrite = Math.Min(remaining, read);
                ms.Write(buffer, 0, toWrite);
            }

            if (read > remaining)
            {
                truncated = true;
            }
        }

        string text = Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        return truncated ? text + " [stderr truncated]" : text;
    }

    private static async Task<string> TryGetOutputAsync(Task<string> outputTask)
    {
        try
        {
            return await outputTask.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            return $"[stderr unavailable: {ex.GetType().Name}]";
        }
    }

    private static void KillProcessTree(Process proc)
    {
        if (proc.HasExited)
        {
            return;
        }

        try
        {
            proc.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (proc.HasExited)
        {
            // The process exited between the state check and Kill.
        }
    }
}
