using System.Diagnostics;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
[Explicit("Controlled offline throughput benchmark; run locally on demand, not in CI.")]
public sealed class RecorderThroughputBenchmarkTests
{
    [Test]
    [TestCase(100, 3)]
    [TestCase(1_000, 3)]
    [TestCase(5_000, 3)]
    public async Task MeasureSustainedRecordingThroughput(
        int targetObsPerSecond,
        int durationSeconds
    )
    {
        using var workspace = new TempWorkspace($"ovl-bench-{targetObsPerSecond}");
        var store = new SqliteSessionStore(workspace.RootPath);
        int totalObservations = targetObsPerSecond * durationSeconds;
        await using var source = new PacedSyntheticBenchmarkSource(
            totalObservations,
            targetObsPerSecond
        );
        string sessionId = $"bench-{targetObsPerSecond}hz";
        long memBefore = GC.GetTotalMemory(forceFullCollection: true);
        Stopwatch sw = Stopwatch.StartNew();
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            sessionId
        );
        sw.Stop();
        long memAfter = GC.GetTotalMemory(forceFullCollection: false);
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        string walPath = dbPath + "-wal";
        long dbBytes = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
        long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;
        double achievedRate = result.CommittedObservationCount / sw.Elapsed.TotalSeconds;
        TestContext.Out.WriteLine(
            $"BENCHMARK target={targetObsPerSecond} obs/s | total={result.CommittedObservationCount} | elapsed={sw.Elapsed.TotalMilliseconds:F1} ms | achieved={achievedRate:F1} obs/s | completeness={result.Completeness} | lost={result.KnownLostCount} | unknownLoss={result.HasUnknownLoss} | dbBytes={dbBytes} | walBytes={walBytes} | deltaManagedBytes={memAfter - memBefore}"
        );
        Assert.That(result.Completeness, Is.EqualTo(CompletenessStatus.Complete));
        Assert.That(result.CommittedObservationCount, Is.EqualTo(totalObservations));
        Assert.That(result.KnownLostCount, Is.EqualTo(0L));
        Assert.That(result.HasUnknownLoss, Is.False);
    }
}
