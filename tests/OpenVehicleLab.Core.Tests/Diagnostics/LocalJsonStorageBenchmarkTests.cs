using System.Collections.Immutable;
using System.Diagnostics;
using NUnit.Framework;
using OpenVehicleLab.Core.Diagnostics;

namespace OpenVehicleLab.Core.Tests.Diagnostics;

[TestFixture]
[Explicit("Manual microbenchmark for OVL-S3 local JSON sidecar read/write/lock/contention performance.")]
public sealed class LocalJsonStorageBenchmarkTests
{
    private const int WarmupIterations = 3;
    private const int MeasuredIterations = 15;

    [Test]
    public void MeasureReadWriteLockScalingAndContentionBenchmarks()
    {
        string rootDir = Path.Combine(Path.GetTempPath(), "ovl-s3-bench-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(rootDir);
        try
        {
            foreach (int entryCount in new[] { 10, 100, 500 })
            {
                BenchmarkFileSizeScale(rootDir, entryCount);
            }

            BenchmarkLockAcquireLatency(rootDir);
            BenchmarkContentionThroughput(rootDir, threadCount: 1);
            BenchmarkContentionThroughput(rootDir, threadCount: 4);
        }
        finally
        {
            if (Directory.Exists(rootDir))
            {
                Directory.Delete(rootDir, recursive: true);
            }
        }
    }

    private static void BenchmarkFileSizeScale(string rootDir, int entryCount)
    {
        string path = Path.Combine(rootDir, $"scale-{entryCount}.json");
        var store = new LocalVehicleHistoryStore(path);
        for (int i = 0; i < entryCount; i++)
        {
            store.Upsert(MakeEntry($"bench-{i:D4}"));
        }

        long fileBytes = new FileInfo(path).Length;

        for (int w = 0; w < WarmupIterations; w++)
        {
            _ = store.LoadAll();
            store.Upsert(MakeEntry("bench-hot"));
        }

        double[] readMs = new double[MeasuredIterations];
        long[] readAlloc = new long[MeasuredIterations];
        double[] writeMs = new double[MeasuredIterations];
        long[] writeAlloc = new long[MeasuredIterations];

        for (int i = 0; i < MeasuredIterations; i++)
        {
            long allocBeforeRead = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            _ = store.LoadAll();
            readMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            readAlloc[i] = GC.GetAllocatedBytesForCurrentThread() - allocBeforeRead;

            long allocBeforeWrite = GC.GetAllocatedBytesForCurrentThread();
            long t1 = Stopwatch.GetTimestamp();
            store.Upsert(MakeEntry("bench-hot"));
            writeMs[i] = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
            writeAlloc[i] = GC.GetAllocatedBytesForCurrentThread() - allocBeforeWrite;
        }

        ReportStats($"Read  (N={entryCount,3}, {fileBytes,7} B)", readMs, readAlloc);
        ReportStats($"Write (N={entryCount,3}, {fileBytes,7} B)", writeMs, writeAlloc);
    }

    private static void BenchmarkLockAcquireLatency(string rootDir)
    {
        string path = Path.Combine(rootDir, "lock-only.json");
        var file = new AtomicLockedJsonFile(path);

        for (int w = 0; w < WarmupIterations; w++)
        {
            _ = file.Read(static () => new List<VehicleHistoryEntry>());
        }

        double[] lockReadMs = new double[MeasuredIterations];
        long[] lockReadAlloc = new long[MeasuredIterations];
        for (int i = 0; i < MeasuredIterations; i++)
        {
            long allocBefore = GC.GetAllocatedBytesForCurrentThread();
            long t0 = Stopwatch.GetTimestamp();
            _ = file.Read(static () => new List<VehicleHistoryEntry>());
            lockReadMs[i] = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            lockReadAlloc[i] = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        }

        ReportStats("Uncontended Lock+MissingRead", lockReadMs, lockReadAlloc);
    }

    private static void BenchmarkContentionThroughput(string rootDir, int threadCount)
    {
        string path = Path.Combine(rootDir, $"contention-{threadCount}.json");
        var store = new LocalVehicleHistoryStore(
            path,
            new LocalJsonStoreOptions(
                lockTimeout: TimeSpan.FromSeconds(30),
                lockPollInterval: TimeSpan.FromMilliseconds(5)));

        const int opsPerThread = 25;
        using var startBarrier = new Barrier(threadCount);
        Thread[] threads = new Thread[threadCount];

        for (int t = 0; t < threadCount; t++)
        {
            int tid = t;
            threads[t] = new Thread(() =>
            {
                startBarrier.SignalAndWait();
                for (int i = 0; i < opsPerThread; i++)
                {
                    store.Upsert(MakeEntry($"t{tid}-op{i}"));
                }
            });
        }

        long t0 = Stopwatch.GetTimestamp();
        foreach (Thread t in threads)
        {
            t.Start();
        }

        foreach (Thread t in threads)
        {
            t.Join();
        }

        TimeSpan elapsed = Stopwatch.GetElapsedTime(t0);
        int totalOps = threadCount * opsPerThread;
        double opsPerSec = totalOps / elapsed.TotalSeconds;
        TestContext.Progress.WriteLine(
            $"Contention ({threadCount} thread(s), {totalOps} ops): total={elapsed.TotalMilliseconds:F2} ms, throughput={opsPerSec:F1} ops/s, mean={elapsed.TotalMilliseconds / totalOps:F3} ms/op");
    }

    private static void ReportStats(string label, double[] samplesMs, long[] allocBytes)
    {
        Array.Sort(samplesMs);
        double p50 = samplesMs[(int)(samplesMs.Length * 0.50)];
        double p95 = samplesMs[Math.Min(samplesMs.Length - 1, (int)(samplesMs.Length * 0.95))];
        double p99 = samplesMs[Math.Min(samplesMs.Length - 1, (int)(samplesMs.Length * 0.99))];
        double mean = samplesMs.Average();
        double meanAlloc = allocBytes.Average();

        TestContext.Progress.WriteLine(
            $"{label}: P50={p50:F3} ms, P95={p95:F3} ms, P99={p99:F3} ms, Mean={mean:F3} ms, MeanAlloc={meanAlloc:F0} B");
    }

    private static VehicleHistoryEntry MakeEntry(string entryId) =>
        new(
            EntryId: entryId,
            FormatVersion: VehicleHistoryEntry.SupportedFormatVersion,
            VehicleProfileId: "bench-veh",
            VehicleSummary: "2012 Synthetic Sedan",
            EntryKind: VehicleHistoryEntryKind.MaintenanceEvent,
            EntrySource: "Benchmark",
            RecordedTimestampUtc: null,
            UserEventDate: "2026-12-17",
            Title: $"Benchmark entry {entryId}",
            Notes: "Synthetic benchmark payload for OVL-S3 scaling measurement.",
            SessionId: "sess-bench-01",
            WorkspaceRoot: null,
            EvidenceDigest: null,
            ReferenceCategory: ReferenceRecordingCategory.None,
            ReferenceTier: ReferenceValidationTier.UserDesignated,
            OperatingConditions: null,
            AssociatedDtcs: ["P0171"],
            CreatedUtc: "2026-12-17 00:00:00 UTC");
}
