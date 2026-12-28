using System.Diagnostics;
using NUnit.Framework;

namespace OpenVehicleLab.Core.Tests.Testing;

[TestFixture]
public sealed class TestProcessRunnerTests
{
    private ProcessRunnerChildAssembly? _childAssembly;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _childAssembly = ProcessRunnerChildAssembly.Create();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        _childAssembly?.Dispose();
        _childAssembly = null;
    }

    private IReadOnlyList<string> BuildChildArgs(params string[] args) =>
        (_childAssembly ?? throw new InvalidOperationException("Child assembly not initialized."))
            .BuildDotnetExecArguments(args);

    [Test]
    public async Task NormalExitCapturesBothStdoutAndStderr()
    {
        ProcessRunResult result = await TestProcessRunner.RunAsync(
            "dotnet",
            BuildChildArgs("stdio"),
            TimeSpan.FromSeconds(15)
        );
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.StdOut, Is.EqualTo("hello-out"));
        Assert.That(result.StdErr, Is.EqualTo("hello-err"));
        Assert.That(result.CleanupFailed, Is.False);
    }

    [Test]
    public async Task InvalidCliInvocationReturnsExitCodeTwo()
    {
        string cliDll = TestPaths.FindBuiltCliAssembly();
        ProcessRunResult result = await TestProcessRunner.RunAsync(
            "dotnet",
            [cliDll, "--unknown-option"],
            TimeSpan.FromSeconds(15)
        );
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StdOut, Is.Empty);
        Assert.That(result.StdErr, Does.Contain("Unknown option"));
    }

    [Test]
    public async Task ConcurrentStdoutAndStderrDoesNotDeadlockAndBoundsOutput()
    {
        // Write >128 KB to both stdout and stderr concurrently (exceeds OS pipe buffers)
        ProcessRunResult result = await TestProcessRunner.RunAsync(
            "dotnet",
            BuildChildArgs("flood"),
            TimeSpan.FromSeconds(20),
            maxOutputBytes: 16 * 1024
        );
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.StdOutTruncated, Is.True);
        Assert.That(result.StdErrTruncated, Is.True);
        Assert.That(result.StdOut.Length, Is.LessThanOrEqualTo(16 * 1024));
        Assert.That(result.StdErr.Length, Is.LessThanOrEqualTo(16 * 1024));
    }

    [Test]
    [Category("Slow")]
    public async Task NonTerminatingProcessTriggersTimeoutAndCleansUpChild()
    {
        string pidFile = Path.Combine(
            Path.GetTempPath(),
            $"ovl-timeout-test-{Guid.NewGuid():N}.pid"
        );
        try
        {
            ProcessRunResult result = await TestProcessRunner.RunAsync(
                "dotnet",
                BuildChildArgs("hang", pidFile),
                TimeSpan.FromSeconds(5)
            );
            Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.TimedOut));
            Assert.That(result.ExitCode, Is.Null);
            Assert.That(result.CleanupFailed, Is.False);
            Assert.That(result.StdOut, Does.Contain("READY"));
            if (
                File.Exists(pidFile)
                && int.TryParse((await File.ReadAllTextAsync(pidFile)).Trim(), out int childPid)
            )
            {
                bool stillRunning = false;
                try
                {
                    using Process proc = Process.GetProcessById(childPid);
                    stillRunning = !proc.HasExited;
                }
                catch (ArgumentException)
                {
                    stillRunning = false;
                }

                Assert.That(
                    stillRunning,
                    Is.False,
                    $"Timed-out child process {childPid} was not terminated."
                );
            }
        }
        finally
        {
            if (File.Exists(pidFile))
            {
                File.Delete(pidFile);
            }
        }
    }

    [Test]
    public async Task StartupFailureIsDistinguishableFromNormalExit()
    {
        string missingExe = Path.Combine(
            Path.GetTempPath(),
            $"ovl-nonexistent-{Guid.NewGuid():N}.exe"
        );
        ProcessRunResult result = await TestProcessRunner.RunAsync(
            missingExe,
            [],
            TimeSpan.FromSeconds(5)
        );
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.StartFailed));
        Assert.That(result.ExitCode, Is.Null);
        Assert.That(result.ErrorMessage, Is.Not.Null.And.Not.Empty);
    }

    [Test]
    public async Task ArgumentBoundariesAndSpacesRemainIntact()
    {
        ProcessRunResult result = await TestProcessRunner.RunAsync(
            "dotnet",
            BuildChildArgs(
                "echo-args",
                "first arg with spaces",
                "two  spaces",
                "plain"
            ),
            TimeSpan.FromSeconds(15)
        );
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.StdOut, Does.Contain("<first arg with spaces>"));
        Assert.That(result.StdOut, Does.Contain("<two  spaces>"));
        Assert.That(result.StdOut, Does.Contain("<plain>"));
    }
}
