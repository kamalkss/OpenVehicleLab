using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace OpenVehicleLab.Core.Tests.Testing;

internal static class TestProcessRunner
{
    public const int DefaultMaxOutputBytes = 1024 * 1024;
    private static readonly TimeSpan CleanupWaitTimeout = TimeSpan.FromSeconds(5);

    public static async Task<ProcessRunResult> RunAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        int maxOutputBytes = DefaultMaxOutputBytes,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOutputBytes);
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
            {
                return new ProcessRunResult(
                    ProcessRunOutcome.StartFailed,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    $"Process.Start returned false for '{fileName}'.",
                    false
                );
            }
        }
        catch (Exception ex)
            when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            return new ProcessRunResult(
                ProcessRunOutcome.StartFailed,
                null,
                string.Empty,
                string.Empty,
                false,
                false,
                ex.Message,
                false
            );
        }

        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
            timeoutCts.Token,
            cancellationToken
        );
        Task<(string Text, bool Truncated)> stdoutTask = ReadBoundedAsync(
            process.StandardOutput,
            maxOutputBytes,
            linkedCts.Token
        );
        Task<(string Text, bool Truncated)> stderrTask = ReadBoundedAsync(
            process.StandardError,
            maxOutputBytes,
            linkedCts.Token
        );
        try
        {
            await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
            (string stdout, bool stdoutTruncated) = await stdoutTask.ConfigureAwait(false);
            (string stderr, bool stderrTruncated) = await stderrTask.ConfigureAwait(false);
            return new ProcessRunResult(
                ProcessRunOutcome.Exited,
                process.ExitCode,
                stdout,
                stderr,
                stdoutTruncated,
                stderrTruncated,
                null,
                false
            );
        }
        catch (OperationCanceledException)
        {
            ProcessRunOutcome outcome = cancellationToken.IsCancellationRequested
                ? ProcessRunOutcome.Cancelled
                : ProcessRunOutcome.TimedOut;
            bool cleanupFailed = await TerminateProcessTreeAsync(process).ConfigureAwait(false);
            (string stdout, bool stdoutTruncated) = await ObservePartialReadAsync(stdoutTask)
                .ConfigureAwait(false);
            (string stderr, bool stderrTruncated) = await ObservePartialReadAsync(stderrTask)
                .ConfigureAwait(false);
            return new ProcessRunResult(
                outcome,
                null,
                stdout,
                stderr,
                stdoutTruncated,
                stderrTruncated,
                outcome == ProcessRunOutcome.TimedOut
                    ? $"Process '{fileName}' exceeded timeout of {timeout.TotalSeconds:F1}s."
                    : $"Process '{fileName}' was cancelled.",
                cleanupFailed
            );
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadBoundedAsync(
        StreamReader reader,
        int maxBytes,
        CancellationToken cancellationToken
    )
    {
        var buffer = new char[4096];
        var builder = new StringBuilder();
        int capturedBytes = 0;
        bool truncated = false;
        try
        {
            while (true)
            {
                int read = await reader
                    .ReadAsync(buffer.AsMemory(), cancellationToken)
                    .ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                if (truncated)
                {
                    continue;
                }

                int chunkBytes = Encoding.UTF8.GetByteCount(buffer, 0, read);
                if (capturedBytes + chunkBytes <= maxBytes)
                {
                    builder.Append(buffer, 0, read);
                    capturedBytes += chunkBytes;
                }
                else
                {
                    for (int i = 0; i < read; i++)
                    {
                        int charBytes = Encoding.UTF8.GetByteCount(buffer, i, 1);
                        if (capturedBytes + charBytes > maxBytes)
                        {
                            truncated = true;
                            break;
                        }

                        builder.Append(buffer[i]);
                        capturedBytes += charBytes;
                    }

                    truncated = true;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Return partial output captured before timeout or cancellation.
        }

        return (builder.ToString(), truncated);
    }

    private static async Task<bool> TerminateProcessTreeAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }

            using var cleanupCts = new CancellationTokenSource(CleanupWaitTimeout);
            await process.WaitForExitAsync(cleanupCts.Token).ConfigureAwait(false);
            return !process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch (OperationCanceledException)
        {
            return !SafeHasExited(process);
        }
        catch (Exception ex) when (ex is Win32Exception or AggregateException)
        {
            return !SafeHasExited(process);
        }
    }

    private static bool SafeHasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static async Task<(string Text, bool Truncated)> ObservePartialReadAsync(
        Task<(string Text, bool Truncated)> readTask
    )
    {
        try
        {
            using var drainCts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            Task completed = await Task.WhenAny(
                    readTask,
                    Task.Delay(Timeout.Infinite, drainCts.Token)
                )
                .ConfigureAwait(false);
            if (completed == readTask && readTask.IsCompletedSuccessfully)
            {
                return await readTask.ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }

        return (string.Empty, false);
    }
}
