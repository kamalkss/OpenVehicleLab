using System.Reflection;
using NUnit.Framework;
using OpenVehicleLab.Core.Tests.Testing;

namespace OpenVehicleLab.Core.Tests;

[TestFixture]
public sealed class CliSmokeTests
{
    private static readonly TimeSpan CliTimeout = TimeSpan.FromSeconds(15);

    [TestCase("--help")]
    [TestCase("-h")]
    [TestCase("")]
    public async Task HelpAndEmptyInvocationsExitZeroAndWriteAccurateHelpToStdout(string arg)
    {
        string[] args = string.IsNullOrEmpty(arg) ? [] : [arg];
        ProcessRunResult result = await RunCliAsync(args);
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(0));
        Assert.That(result.StdErr, Is.Empty);
        Assert.That(result.StdOut, Does.Contain("OpenVehicleLab"));
        Assert.That(result.StdOut, Does.Contain("--help"));
        Assert.That(result.StdOut, Does.Contain("no vehicle or hardware access").IgnoreCase);
        Assert.That(result.StdOut, Does.Contain("preview"));
        Assert.That(result.StdOut, Does.Contain("simulate"));
        Assert.That(result.StdOut, Does.Contain("diagnose"));
        Assert.That(result.StdOut, Does.Contain("inspect"));
        Assert.That(result.StdOut, Does.Contain("replay"));
        Assert.That(result.StdOut, Does.Contain("export"));
    }

    [TestCase("--unknown-option", "Unknown option")]
    [TestCase("unknown-command", "Unknown command")]
    public async Task InvalidInvocationsExitTwoAndWriteErrorToStderrWithoutStackTrace(
        string arg,
        string expectedFragment
    )
    {
        ProcessRunResult result = await RunCliAsync([arg]);
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StdOut, Is.Empty);
        Assert.That(result.StdErr, Does.Contain(expectedFragment));
        Assert.That(result.StdErr, Does.Contain("ovl --help"));
        Assert.That(result.StdErr, Does.Not.Contain("Exception"));
        Assert.That(result.StdErr, Does.Not.Contain("   at "));
    }

    [Test]
    public async Task ExtraArgumentAfterHelpExitsTwoAndWritesErrorToStderr()
    {
        ProcessRunResult result = await RunCliAsync(["--help", "extra"]);
        Assert.That(result.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(result.ExitCode, Is.EqualTo(2));
        Assert.That(result.StdOut, Is.Empty);
        Assert.That(result.StdErr, Does.Contain("Unexpected argument"));
    }

    [Test]
    public async Task PreviewCommandProducesDeterministicSyntheticDigestAndRejectsBadInputs()
    {
        ProcessRunResult run1 = await RunCliAsync([
            "preview",
            "--scenario",
            "clean-warmup",
            "--seed",
            "42",
        ]);
        ProcessRunResult run2 = await RunCliAsync([
            "preview",
            "--scenario",
            "clean-warmup",
            "--seed",
            "42",
        ]);
        Assert.That(run1.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(run1.ExitCode, Is.EqualTo(0));
        Assert.That(run1.StdErr, Is.Empty);
        Assert.That(run1.StdOut, Does.Contain("Origin: Synthetic"));
        Assert.That(run1.StdOut, Does.Contain("Observations: 15"));
        Assert.That(run1.StdOut, Does.Contain("Evidence digest: ovl-evid-1:sha256:"));
        Assert.That(run1.StdOut, Does.Contain("Persistence: None"));
        Assert.That(run2.StdOut, Is.EqualTo(run1.StdOut));
        ProcessRunResult badScenario = await RunCliAsync(["preview", "--scenario", "nonexistent"]);
        Assert.That(badScenario.ExitCode, Is.EqualTo(2));
        Assert.That(badScenario.StdErr, Does.Contain("Unknown scenario"));
        ProcessRunResult badSeed = await RunCliAsync([
            "preview",
            "--scenario",
            "clean-warmup",
            "--seed",
            "not-a-number",
        ]);
        Assert.That(badSeed.ExitCode, Is.EqualTo(2));
        Assert.That(badSeed.StdErr, Does.Contain("Invalid unsigned 64-bit seed"));
    }

    [Test]
    public async Task DiagnoseCommandInvestigatesManualDtcAndOfflineFixtureWithoutHardwareAccess()
    {
        string fixturePath = Path.Combine(
            TestPaths.FindRepositoryRoot(),
            "fixtures",
            "synthetic",
            "diagnostics-v1",
            "diagnostic_fixtures.json");

        ProcessRunResult dtcRun = await RunCliAsync(["diagnose", "--dtc", "P0118"]);
        Assert.That(dtcRun.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(dtcRun.ExitCode, Is.EqualTo(0));
        Assert.That(dtcRun.StdErr, Is.Empty);
        Assert.That(dtcRun.StdOut, Does.Contain("P0118"));
        Assert.That(dtcRun.StdOut, Does.Contain("Coolant temperature sensor 1: signal too high"));
        Assert.That(dtcRun.StdOut, Does.Contain("Physical hardware access: None"));

        ProcessRunResult anomalyRun = await RunCliAsync([
            "diagnose",
            "--fixture",
            fixturePath,
            "--case",
            "sensor_anomaly_without_dtc",
        ]);
        Assert.That(anomalyRun.Outcome, Is.EqualTo(ProcessRunOutcome.Exited));
        Assert.That(anomalyRun.ExitCode, Is.EqualTo(0));
        Assert.That(anomalyRun.StdErr, Is.Empty);
        Assert.That(anomalyRun.StdOut, Does.Contain("ovl.rule.demo.stuck_ect_during_run"));
        Assert.That(anomalyRun.StdOut, Does.Contain("Absence of reported DTCs does not prove a healthy"));

        ProcessRunResult badDtc = await RunCliAsync(["diagnose", "--dtc", "INVALID"]);
        Assert.That(badDtc.ExitCode, Is.EqualTo(2));
        Assert.That(badDtc.StdErr, Does.Contain("Invalid '--dtc' value"));
    }

    private static Task<ProcessRunResult> RunCliAsync(string[] args)
    {
        string cliDll = TestPaths.FindBuiltCliAssembly();
        var fullArgs = new List<string>(args.Length + 1) { cliDll };
        fullArgs.AddRange(args);
        return TestProcessRunner.RunAsync("dotnet", fullArgs, CliTimeout);
    }
}
