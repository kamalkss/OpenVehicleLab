using System.Diagnostics;
using System.Runtime.InteropServices;
using NUnit.Framework;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Simulation;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

[TestFixture]
[Explicit("Performance benchmark; run locally on demand, not in default CI.")]
public sealed class InspectionThroughputBenchmarkTests
{
    private const int WarmupIterations = 5;
    private const int MeasuredIterations = 50;

    [Test]
    public async Task MeasureInspectAsyncLatencyAndAllocationsAcrossWorkloads()
    {
        TestContext.Out.WriteLine(
            $"ENV OS={RuntimeInformation.OSDescription} | Arch={RuntimeInformation.OSArchitecture} | Framework={RuntimeInformation.FrameworkDescription} | CPUs={Environment.ProcessorCount}"
        );

        using var workspace = new TempWorkspace("ovl-inspect-bench");
        var store = new SqliteSessionStore(workspace.RootPath);

        await RecordScenarioAsync(store, ScenarioCatalog.CleanWarmupId, 42UL, "bench-warmup");
        await RecordScenarioAsync(store, ScenarioCatalog.CleanWarmup5MinId, 42UL, "bench-warmup-5m");
        await RecordCustomAsync(store, new PacedSyntheticBenchmarkSource(5_000, 1_000), "bench-5k-noq");
        await RecordCustomAsync(store, new BenchmarkQualitySource(5_000, qualityEveryN: 50), "bench-5k-qual");
        await RecordCustomAsync(store, new PacedSyntheticBenchmarkSource(25_000, 5_000), "bench-25k-noq");

        string[] sessionIds =
        [
            "bench-warmup",
            "bench-warmup-5m",
            "bench-5k-noq",
            "bench-5k-qual",
            "bench-25k-noq",
        ];

        foreach (string sessionId in sessionIds)
        {
            SessionInspectionSnapshot probe = await store.InspectAsync(sessionId);
            for (int w = 0; w < WarmupIterations; w++)
            {
                _ = await store.InspectAsync(sessionId);
            }

            double[] latenciesMs = new double[MeasuredIterations];
            long totalAllocated = 0;
            for (int i = 0; i < MeasuredIterations; i++)
            {
                long allocBefore = GC.GetAllocatedBytesForCurrentThread();
                long startTs = Stopwatch.GetTimestamp();
                SessionInspectionSnapshot snap = await store.InspectAsync(sessionId);
                long endTs = Stopwatch.GetTimestamp();
                long allocAfter = GC.GetAllocatedBytesForCurrentThread();

                Assert.That(snap.CommitCursor, Is.EqualTo(probe.CommitCursor));
                latenciesMs[i] = Stopwatch.GetElapsedTime(startTs, endTs).TotalMilliseconds;
                totalAllocated += Math.Max(0L, allocAfter - allocBefore);
            }

            Array.Sort(latenciesMs);
            double meanMs = latenciesMs.Average();
            double p50Ms = Percentile(latenciesMs, 0.50);
            double p95Ms = Percentile(latenciesMs, 0.95);
            double p99Ms = Percentile(latenciesMs, 0.99);
            double meanAllocBytes = (double)totalAllocated / MeasuredIterations;

            string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
            string walPath = dbPath + "-wal";
            long dbBytes = File.Exists(dbPath) ? new FileInfo(dbPath).Length : 0;
            long walBytes = File.Exists(walPath) ? new FileInfo(walPath).Length : 0;

            TestContext.Out.WriteLine(
                $"INSPECT_BENCH session={sessionId} | cursor={probe.CommitCursor} | obs={probe.ObservationCount} | qual={probe.QualityEventCount} | completeness={probe.Completeness} | p50_ms={p50Ms:F3} | p95_ms={p95Ms:F3} | p99_ms={p99Ms:F3} | mean_ms={meanMs:F3} | mean_alloc_bytes={meanAllocBytes:F0} | db_bytes={dbBytes} | wal_bytes={walBytes}"
            );
        }
    }

    private static async Task RecordScenarioAsync(
        SqliteSessionStore store,
        string scenarioId,
        ulong seed,
        string sessionId
    )
    {
        await using DeterministicScenarioSource source = ScenarioCatalog.CreateSource(scenarioId, seed);
        RecordingResult result = await RecordingCoordinator.RecordAsync(
            source,
            store,
            RecordingOptions.Default,
            sessionId
        );
        Assert.That(result.FinalizationConfirmed, Is.True);
    }

    private static async Task RecordCustomAsync(
        SqliteSessionStore store,
        IObservationSource source,
        string sessionId
    )
    {
        await using (source)
        {
            RecordingResult result = await RecordingCoordinator.RecordAsync(
                source,
                store,
                RecordingOptions.Default,
                sessionId
            );
            Assert.That(result.FinalizationConfirmed, Is.True);
        }
    }

    private static double Percentile(double[] sortedValues, double percentile)
    {
        int index = (int)Math.Ceiling(percentile * sortedValues.Length) - 1;
        index = Math.Clamp(index, 0, sortedValues.Length - 1);
        return sortedValues[index];
    }
}
