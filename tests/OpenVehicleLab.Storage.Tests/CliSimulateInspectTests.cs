using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
public sealed class CliSimulateInspectTests
{
    private static readonly string CliAssemblyPath = ResolveCliAssemblyPath();

    [Test]
    [Category("Slow")]
    public void SimulateAndInspectCompleteSessionSucceeds()
    {
        using var workspace = new TempWorkspace("ovl-cli-sim");
        (int simExit, string simOut, string simErr) = RunCli(
            "simulate",
            "--scenario",
            "clean-warmup",
            "--seed",
            "42",
            "--workspace",
            workspace.RootPath,
            "--session",
            "cli-clean-01"
        );
        Assert.That(simExit, Is.EqualTo(0), $"STDERR: {simErr}");
        Assert.That(simOut, Does.Contain("Session: cli-clean-01"));
        Assert.That(simOut, Does.Contain("Completeness: Complete"));
        Assert.That(simOut, Does.Contain("Physical hardware access: None"));
        Assert.That(simErr, Is.Empty);
        (int inspExit, string inspOut, string inspErr) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            "cli-clean-01",
            "--require-complete"
        );
        Assert.That(inspExit, Is.EqualTo(0), $"STDERR: {inspErr}");
        Assert.That(inspOut, Does.Contain("Session: cli-clean-01"));
        Assert.That(inspOut, Does.Contain("Completeness: Complete"));
        Assert.That(inspOut, Does.Contain("Journal mode: wal").IgnoreCase);
        Assert.That(inspErr, Is.Empty);
    }

    [Test]
    [Category("Slow")]
    public void InspectIncompleteSessionExitsZeroByDefaultAndNonZeroWithRequireComplete()
    {
        using var workspace = new TempWorkspace("ovl-cli-incomplete");
        (int simExit, string simOut, string simErr) = RunCli(
            "simulate",
            "--scenario",
            "disruption-and-reset",
            "--seed",
            "42",
            "--workspace",
            workspace.RootPath,
            "--session",
            "cli-disrupt-01"
        );
        Assert.That(simExit, Is.EqualTo(0), $"STDERR: {simErr}");
        Assert.That(simOut, Does.Contain("Completeness: Incomplete"));
        (int inspExit, string inspOut, _) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            "cli-disrupt-01"
        );
        Assert.That(inspExit, Is.EqualTo(0));
        Assert.That(inspOut, Does.Contain("Completeness: Incomplete"));
        Assert.That(inspOut, Does.Contain("Unknown loss: True"));
        (int reqExit, _, string reqErr) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            "cli-disrupt-01",
            "--require-complete"
        );
        Assert.That(reqExit, Is.Not.EqualTo(0));
        Assert.That(reqErr, Does.Contain("Incomplete"));
    }

    [Test]
    public void InspectMissingSessionReturnsNonZero()
    {
        using var workspace = new TempWorkspace("ovl-cli-missing");
        (int exitCode, _, string stderr) = RunCli(
            "inspect",
            "--workspace",
            workspace.RootPath,
            "--session",
            "does-not-exist"
        );
        Assert.That(exitCode, Is.Not.EqualTo(0));
        Assert.That(stderr, Does.Contain("not found").IgnoreCase);
    }

    [Test]
    public void HelpAdvertisesSimulateAndInspectWithoutUnimplementedCommands()
    {
        (int exitCode, string stdout, string stderr) = RunCli("--help");
        Assert.That(exitCode, Is.EqualTo(0));
        Assert.That(stderr, Is.Empty);
        Assert.That(stdout, Does.Contain("preview"));
        Assert.That(stdout, Does.Contain("simulate"));
        Assert.That(stdout, Does.Contain("inspect"));
        Assert.That(stdout, Does.Contain("replay"));
        Assert.That(stdout, Does.Contain("export"));
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(params string[] args)
    {
        Assert.That(
            File.Exists(CliAssemblyPath),
            Is.True,
            $"CLI assembly not found at '{CliAssemblyPath}'."
        );
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(CliAssemblyPath);
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process =
            Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start CLI process.");
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit(15_000);
        return (process.ExitCode, stdout, stderr);
    }

    private static string ResolveCliAssemblyPath()
    {
        AssemblyMetadataAttribute? attr = typeof(CliSimulateInspectTests)
            .Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a =>
                string.Equals(a.Key, "OpenVehicleLab.CliAssemblyPath", StringComparison.Ordinal)
            );
        if (attr?.Value is null)
        {
            throw new InvalidOperationException(
                "Missing OpenVehicleLab.CliAssemblyPath AssemblyMetadata."
            );
        }

        return Path.GetFullPath(attr.Value);
    }
}
