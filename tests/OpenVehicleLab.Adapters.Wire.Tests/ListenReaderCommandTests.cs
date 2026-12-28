using NUnit.Framework;
using OpenVehicleLab.Cli;
using OpenVehicleLab.Cli.Commands;
using OpenVehicleLab.Core.Authorization;
using OpenVehicleLab.Core.Diagnostics;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Storage.Sqlite;
using OpenVehicleLab.TestSupport;

namespace OpenVehicleLab.Adapters.Wire.Tests;

/// <summary>The desk-bench listening command, against the real reader logic and an invented car. No port is opened.</summary>
[TestFixture]
public sealed class ListenReaderCommandTests
{
    private const string SessionId = "listen-reader-test";

    [TestCase("--disarmed")]
    [TestCase("--active")]
    public async Task ItRecordsWhatTheReaderHearsAndAsksNothing(string firmware)
    {
        using PretendCarBench bench = new PretendCarBench(firmware).Grant(OpenScope.BenchPretendCar);
        (int exit, string output, string error) = await Run(bench, Arguments(bench));

        Assert.That(exit, Is.EqualTo(ExitCodes.Success), error);
        await using var reader = await new SqliteSessionStore(bench.Workspace).OpenTerminalSnapshotAsync(SessionId);
        CanFrameProjectionSummary can = (await CanFrameProjection.BuildAsync(reader)).Summary;
        Assert.Multiple(() =>
        {
            Assert.That(can.ValidFrameCount, Is.GreaterThan(10));
            Assert.That(can.Keys.Any(k => k.Key.CanId is >= 0x7DF and <= 0x7EF), Is.False, "Nothing was asked, so nothing answered.");
            Assert.That(output, Does.Contain($"Frames: {can.ValidFrameCount} "));
            Assert.That(output, Does.Contain("Lost: 0"));
            Assert.That(bench.Board, Is.Null, "The port must be closed again.");
        });
    }

    [TestCase(null)]
    [TestCase(OpenScope.G1CanListenOnly)]
    [TestCase(OpenScope.G3CarRead)]
    public async Task WithoutTheBenchPermissionThePortStaysClosed(OpenScope? granted)
    {
        using var bench = new PretendCarBench("--disarmed");
        if (granted is { } scope)
        {
            bench.Grant(scope);
        }

        (int exit, _, string error) = await Run(bench, Arguments(bench));
        Assert.Multiple(() =>
        {
            Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
            Assert.That(bench.OpenCount, Is.Zero);
            Assert.That(error, Does.Contain("BenchPretendCar").And.Contain(PretendCarBench.BuildId));
            Assert.That(Directory.Exists(bench.Workspace), Is.False, "A refused run must leave no session behind.");
        });
    }

    [Test]
    public async Task APulledCableIsNeverReportedAsSuccess()
    {
        using PretendCarBench bench = new PretendCarBench("--disarmed").Grant(OpenScope.BenchPretendCar);
        Task<(int Exit, string Output, string Error)> run = Run(bench, Arguments(bench, seconds: "30"));
        while (!run.IsCompleted && !File.Exists(WorkspacePaths.GetDatabasePath(bench.Workspace, SessionId)))
        {
            await Task.Delay(20);
        }

        bench.StopBoard();
        (int exit, string output, _) = await run;
        Assert.That(exit, Is.EqualTo(ExitCodes.RecordingFailed));
        Assert.That(output, Does.Contain(nameof(CompletenessStatus.Incomplete)));
    }

    [TestCase("--port", "COM9")]
    [TestCase("--workspace", "somewhere")]
    [TestCase("--port", "COM9", "--workspace", "somewhere", "--duration", "0")]
    [TestCase("--port", "COM9", "--workspace", "somewhere", "--duration", "301")]
    [TestCase("--port", "COM9", "--workspace", "somewhere", "--send", "010C")]
    [TestCase("--port", "COM8", "--workspace", "somewhere")]
    public async Task WrongArgumentsOpenNothing(params string[] arguments)
    {
        using PretendCarBench bench = new PretendCarBench().Grant(OpenScope.BenchPretendCar);
        (int exit, _, string error) = await Run(bench, arguments);
        Assert.That(exit, Is.EqualTo(ExitCodes.InvalidUsage));
        Assert.That(error, Is.Not.Empty);
        Assert.That(bench.OpenCount, Is.Zero);
    }

    private static string[] Arguments(PretendCarBench bench, string seconds = "2") =>
        ["--port", "COM9", "--workspace", bench.Workspace, "--duration", seconds, "--session", SessionId];

    private static async Task<(int Exit, string Output, string Error)> Run(PretendCarBench bench, string[] arguments)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int exit = await ListenReaderCommand.RunAsync(arguments, output, error, bench.Config);
        return (exit, output.ToString(), error.ToString());
    }
}
