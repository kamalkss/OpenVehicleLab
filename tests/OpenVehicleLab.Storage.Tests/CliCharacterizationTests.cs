using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// Process-level characterization tests locking down CLI subcommand help, argument validation,
/// stdout/stderr separation, and semantic exit codes prior to CommandDispatcher decomposition.
/// </summary>
[TestFixture]
public sealed class CliCharacterizationTests
{
    private static readonly string CliAssemblyPath = ResolveCliAssemblyPath();

    [TestCase("preview", "Usage: ovl preview")]
    [TestCase("simulate", "Usage: ovl simulate")]
    [TestCase("inspect", "Usage: ovl inspect")]
    [TestCase("replay", "Usage: ovl replay")]
    [TestCase("export", "Usage: ovl export")]
    [TestCase("export-can", "Usage: ovl export-can")]
    [TestCase("listen-reader", "Usage: ovl listen-reader")]
    [TestCase("acquire", "Usage: ovl acquire")]
    public void SubcommandHelpExitsZeroAndWritesUsageToStdout(string command, string expectedUsage)
    {
        (int exitCode, string stdout, string stderr) = RunCli(command, "--help");

        Assert.That(exitCode, Is.EqualTo(0));
        Assert.That(stderr, Is.Empty);
        Assert.That(stdout, Does.Contain(expectedUsage));
    }

    [TestCase("preview", "--bogus")]
    [TestCase("simulate", "--bogus")]
    [TestCase("inspect", "--bogus")]
    [TestCase("replay", "--bogus")]
    [TestCase("export", "--bogus")]
    [TestCase("export-can", "--bogus")]
    [TestCase("listen-reader", "--bogus")]
    [TestCase("acquire", "--bogus")]
    public void SubcommandUnknownOptionExitsTwoWithoutStackTrace(string command, string option)
    {
        (int exitCode, string stdout, string stderr) = RunCli(command, option);

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stdout, Is.Empty);
        Assert.That(stderr, Does.Contain("Unknown option"));
        Assert.That(stderr, Does.Not.Contain("Exception"));
    }

    [Test]
    public void ExportSqliteWithDecoderOptionExitsTwo()
    {
        using var workspace = new TempWorkspace("ovl-char-exp");

        (int exitCode, string stdout, string stderr) = RunCli(
            "export", "--workspace", workspace.RootPath, "--session", "s1",
            "--format", "sqlite", "--output", Path.Combine(workspace.RootPath, "out.sqlite"),
            "--decoder", "v1");

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stdout, Is.Empty);
        Assert.That(stderr, Does.Contain("--decoder"));
    }

    [Test]
    public void ReplayMissingSessionExitsFour()
    {
        using var workspace = new TempWorkspace("ovl-char-rep");

        (int exitCode, string stdout, string stderr) = RunCli(
            "replay", "--workspace", workspace.RootPath, "--session", "missing-01", "--digest");

        Assert.That(exitCode, Is.EqualTo(4));
        Assert.That(stdout, Is.Empty);
        Assert.That(stderr, Does.Contain("not found").IgnoreCase);
    }

    [Test]
    public void AcquireRequiresExplicitPortBeforeAnyHardwareAccess()
    {
        using var workspace = new TempWorkspace("ovl-acquire-port");

        (int exitCode, string stdout, string stderr) = RunCli(
            "acquire", "--workspace", workspace.RootPath);

        Assert.That(exitCode, Is.EqualTo(2));
        Assert.That(stdout, Is.Empty);
        Assert.That(stderr, Does.Contain("specific port is required").IgnoreCase);
        Assert.That(Directory.Exists(Path.Combine(workspace.RootPath, "sessions")), Is.False);
    }

    [Test]
    [Category("Slow")]
    public void ExportCsvDestinationConflictExitsEight()
    {
        using var workspace = new TempWorkspace("ovl-char-conflict");

        (int simExit, _, string simErr) = RunCli(
            "simulate", "--scenario", "clean-warmup", "--seed", "42",
            "--workspace", workspace.RootPath, "--session", "conflict-01");
        Assert.That(simExit, Is.EqualTo(0), simErr);

        string existingDir = Path.Combine(workspace.RootPath, "already-here");
        Directory.CreateDirectory(existingDir);

        (int expExit, string expOut, string expErr) = RunCli(
            "export", "--workspace", workspace.RootPath, "--session", "conflict-01",
            "--format", "csv", "--output", existingDir);

        Assert.That(expExit, Is.EqualTo(8));
        Assert.That(expOut, Is.Empty);
        Assert.That(expErr, Does.Contain("already exists").IgnoreCase);
    }

    [Test]
    [Category("Slow")]
    public void ReplayIncompleteSessionExitsZeroByDefaultAndFiveWithRequireComplete()
    {
        using var workspace = new TempWorkspace("ovl-char-incomp");

        (int simExit, _, string simErr) = RunCli(
            "simulate", "--scenario", "disruption-and-reset", "--seed", "42",
            "--workspace", workspace.RootPath, "--session", "incomp-01");
        Assert.That(simExit, Is.EqualTo(0), simErr);

        (int rep0, string repOut, string repErr) = RunCli(
            "replay", "--workspace", workspace.RootPath, "--session", "incomp-01", "--digest");
        Assert.That(rep0, Is.EqualTo(0), repErr);
        Assert.That(repOut, Does.Contain("Completeness: Incomplete"));

        (int repReq, _, string repReqErr) = RunCli(
            "replay", "--workspace", workspace.RootPath, "--session", "incomp-01", "--digest", "--require-complete");
        Assert.That(repReq, Is.EqualTo(5));
        Assert.That(repReqErr, Does.Contain("Incomplete"));
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add(CliAssemblyPath);
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start CLI process.");
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        bool exited = process.WaitForExit(15_000);
        Assert.That(exited, Is.True, "CLI process did not exit within 15 seconds.");
        return (process.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult());
    }

    private static string ResolveCliAssemblyPath()
    {
        AssemblyMetadataAttribute? attr = typeof(CliCharacterizationTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => string.Equals(a.Key, "OpenVehicleLab.CliAssemblyPath", StringComparison.Ordinal));
        return Path.GetFullPath(attr?.Value ?? throw new InvalidOperationException("Missing CliAssemblyPath metadata."));
    }
}
