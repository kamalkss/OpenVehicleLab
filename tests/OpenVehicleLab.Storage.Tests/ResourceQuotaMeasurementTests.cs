using System.Globalization;
using NUnit.Framework;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>F-R2: measures real on-disk growth against the writer's logical quota estimate.</summary>
[TestFixture]
public sealed class ResourceQuotaMeasurementTests
{
    private const long OverheadPerRecord = RecordingOptions.MetadataOverheadBytes; // what RecordingCoordinator budgets

    private static Provenance TestProvenance() =>
        new(EvidenceOrigin.Synthetic, AcquisitionMethod.Generator, ProvenanceVerification.SyntheticDeclared,
            "ovl-sim", "1.0.0", "ovl-sim", "1.0.0", "quota-measure", "1.0", null, 7UL);

    private static AssembledRecord RawRecord(long idx, int payloadBytes) =>
        new(idx, RecordKind.RawBytes, new ClockTimestamp(1, idx * 10), "sim/quota/raw", idx,
            Sample: null, RawPayload: OwnedBytes.CopyFrom("raw-v1", new byte[payloadBytes]), Quality: null);

    private static long Size(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;

    /// <summary>Appends <paramref name="batches"/> batches of <paramref name="recordsPerBatch"/> records and returns worst per-batch under-estimate.</summary>
    private static async Task<(long WorstOvershoot, long FinalActual, long FinalLogical, long Shm)> MeasureAsync(
        string label, int batches, int recordsPerBatch, int payloadBytes, long clockSegmentStringBytes = 0)
    {
        using var workspace = new TempWorkspace("ovl-quota-measure");
        var store = new SqliteSessionStore(workspace.RootPath);
        string sessionId = "measure-" + new string(label.Where(char.IsAsciiLetterOrDigit).ToArray());
        var init = new SessionInitRequest(sessionId, "1.0", TestProvenance(), DateTimeOffset.UtcNow,
            new RecordingOptions { LogicalStorageQuotaBytes = long.MaxValue / 4 });
        string dbPath = WorkspacePaths.GetDatabasePath(workspace.RootPath, sessionId);
        long worst = long.MinValue;
        long logicalSum = 0;
        long idx = 0;
        long cursor = 0;
        long shm = 0;
        await using (ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None))
        {
            await writer.MarkRecordingAsync(CancellationToken.None);
            for (int b = 0; b < batches; b++)
            {
                long before = Size(dbPath) + Size(dbPath + "-wal");
                var segs = new List<RegisteredClockSegment>();
                if (b == 0)
                {
                    string sourceId = "s" + new string('x', (int)Math.Max(0, clockSegmentStringBytes / 2));
                    segs.Add(new RegisteredClockSegment(new ClockSegment(1, sourceId, "k" + new string('y', (int)Math.Max(0, clockSegmentStringBytes / 2)), 1_000_000), 0));
                }

                var recs = new List<AssembledRecord>();
                for (int r = 0; r < recordsPerBatch; r++)
                {
                    recs.Add(RawRecord(++idx, payloadBytes));
                }

                // The estimate the production path hands the writer: coordinator budgets 128 bytes per record and per segment.
                long estimate = (recs.Count + segs.Count) * OverheadPerRecord + (long)recs.Count * payloadBytes;
                var batch = new EvidenceBatch(cursor, segs, recs, estimate);
                CommitReceipt receipt = await writer.AppendBatchAsync(batch, CancellationToken.None);
                cursor = receipt.LastCommittedAppendIndex;
                logicalSum += estimate;
                long after = Size(dbPath) + Size(dbPath + "-wal");
                worst = Math.Max(worst, after - (before + estimate));
                shm = Size(dbPath + "-shm");
            }

            long actual = Size(dbPath) + Size(dbPath + "-wal");
            TestContext.Out.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"[R2] {label,-34} batches={batches,5} rec/batch={recordsPerBatch,5} payload={payloadBytes,6}B  logical(sum est)={logicalSum,10}  actual(db+wal)={actual,10} (db={Size(dbPath),9} wal={Size(dbPath + "-wal"),9})  shm={shm,7}  worst per-batch overshoot={worst,8}B  actual/logical={(double)actual / logicalSum:F2}"));
            return (worst, actual, logicalSum, shm);
        }
    }

    [Test, Explicit("Measurement harness; prints a table. Run with --filter Name~QuotaAccountingMeasurement")]
    public async Task QuotaAccountingMeasurement()
    {
        await MeasureAsync("1rec x 8B", 300, 1, 8);
        await MeasureAsync("1rec x 64B", 300, 1, 64);
        await MeasureAsync("16rec x 64B", 100, 16, 64);
        await MeasureAsync("256rec x 64B", 20, 256, 64);
        await MeasureAsync("1rec x 1KiB", 200, 1, 1024);
        await MeasureAsync("32rec x 4KiB", 30, 32, 4096);
        await MeasureAsync("1rec x 60KiB", 50, 1, 60 * 1024);
        await MeasureAsync("1rec x 1KiB long", 2000, 1, 1024);
        await MeasureAsync("segment strings 256B", 5, 1, 8, clockSegmentStringBytes: 250);
    }

    private static long OnDiskBytes(string dbPath) => Size(dbPath) + Size(dbPath + "-wal") + Size(dbPath + "-shm");

    private static EvidenceBatch OneSegmentOneRecordBatch()
    {
        // Direct-writer caller with a deliberately tiny caller-side estimate: only the writer's own accounting can catch it.
        string longName = new('s', 120);
        var seg = new RegisteredClockSegment(new ClockSegment(1, longName, new string('k', 120), 1_000_000), 0);
        return new EvidenceBatch(0, [seg], [RawRecord(1, 8)], EstimatedPayloadBytes: 0);
    }

    /// <summary>Returns on-disk bytes (db + wal + shm) of a freshly created, Recording, empty session.</summary>
    private static async Task<long> EmptyRecordingSessionBytesAsync()
    {
        using var workspace = new TempWorkspace("ovl-quota-baseline");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest("baseline-a", "1.0", TestProvenance(), DateTimeOffset.UtcNow, RecordingOptions.Default);
        await using ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);
        return OnDiskBytes(WorkspacePaths.GetDatabasePath(workspace.RootPath, "baseline-a"));
    }

    [Test]
    public async Task QuotaCountsShmClockSegmentStringsAndRowOverheadNotJustPayload()
    {
        long baseline = await EmptyRecordingSessionBytesAsync();

        // 300 bytes of headroom over the real on-disk size. The batch's logical footprint is
        // 8 payload + 2x120 segment strings + row/segment fixed overhead (> 300), but the pre-fix estimate was 8 bytes
        // and it ignored -shm entirely, so it accepted the batch and exceeded the quota.
        using var workspace = new TempWorkspace("ovl-quota-tight");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest("tight-b", "1.0", TestProvenance(), DateTimeOffset.UtcNow,
            new RecordingOptions { LogicalStorageQuotaBytes = baseline + 300 });
        await using ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);

        IOException ex = Assert.ThrowsAsync<IOException>(async () =>
            await writer.AppendBatchAsync(OneSegmentOneRecordBatch(), CancellationToken.None))!;
        Assert.That(ex.Message, Does.Contain("quota").IgnoreCase);

        SessionInspectionSnapshot snapshot = await store.InspectAsync("tight-b");
        Assert.That(snapshot.CommitCursor, Is.EqualTo(0L), "A rejected batch must not partially commit.");
    }

    [Test]
    [Category("Slow")]
    public async Task QuotaWithAmpleHeadroomStillAcceptsTheSameBatch()
    {
        long baseline = await EmptyRecordingSessionBytesAsync();
        using var workspace = new TempWorkspace("ovl-quota-ample");
        var store = new SqliteSessionStore(workspace.RootPath);
        var init = new SessionInitRequest("ample-c", "1.0", TestProvenance(), DateTimeOffset.UtcNow,
            new RecordingOptions { LogicalStorageQuotaBytes = baseline + 64 * 1024 });
        await using ISessionWriter writer = await store.CreateSessionAsync(init, CancellationToken.None);
        await writer.MarkRecordingAsync(CancellationToken.None);

        CommitReceipt receipt = await writer.AppendBatchAsync(OneSegmentOneRecordBatch(), CancellationToken.None);
        Assert.That(receipt.CommittedRecordCount, Is.EqualTo(1));
    }

    [Test]
    [Category("Slow")]
    public async Task WalAndShmSlackStayBoundedRegardlessOfBatchCount()
    {
        // Documents the constant (not growing) slack the soft quota tolerates: WAL is capped by SQLite's default
        // 1000-page auto-checkpoint (~4.1 MiB incl. frame headers) plus the 32 KiB -shm index.
        (_, long actualBytes, long logicalBytes, long shm) = await MeasureAsync("slackbound", 1500, 1, 64);
        long slack = actualBytes - logicalBytes;
        Assert.That(slack, Is.LessThan(5L * 1024 * 1024), $"actual={actualBytes} logical={logicalBytes}");
        Assert.That(shm, Is.LessThanOrEqualTo(64 * 1024));
    }
}
