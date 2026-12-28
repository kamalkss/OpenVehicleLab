using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Replay;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// F-S4: <c>InspectAsync</c> must reject every malformed kind=1 (SyntheticSample) / kind=2 (RawBytes)
/// row that deep verification (open snapshot + replay + canonical hash) rejects. Fixtures are raw SQL.
/// Record 1 and 4 are RawBytes, record 2 is a Valid sample (mantissa 12345, exp -2), record 3 is a Missing sample.
/// </summary>
[TestFixture]
public sealed class SqliteInspectionParityTests
{
    private static readonly string Id129 = new('a', 129);
    private static readonly string Id128 = new('a', 128);

    // (name, sql applied to a STRICT fixture). Row 2 = Valid sample, row 3 = Missing sample, row 1 = RawBytes.
    private static IEnumerable<TestCaseData> MalformedStrictCases()
    {
        // kind=1 truth table
        yield return Case("valid-without-value", "UPDATE records SET mantissa = NULL, scale_exponent = NULL WHERE append_index = 2;");
        yield return Case("valid-mantissa-only", "UPDATE records SET scale_exponent = NULL WHERE append_index = 2;");
        yield return Case("valid-exponent-only", "UPDATE records SET mantissa = NULL WHERE append_index = 2;");
        yield return Case("missing-with-value", "UPDATE records SET mantissa = 5, scale_exponent = 0 WHERE append_index = 3;");
        yield return Case("missing-with-partial-value", "UPDATE records SET mantissa = 5 WHERE append_index = 3;");
        yield return Case("unsupported-valid", "UPDATE records SET availability = 2 WHERE append_index = 2;");
        yield return Case("notapplicable-valid", "UPDATE records SET availability = 4 WHERE append_index = 2;");
        yield return Case("exponent-above-range", "UPDATE records SET scale_exponent = 19 WHERE append_index = 2;");
        yield return Case("exponent-below-range", "UPDATE records SET scale_exponent = -19 WHERE append_index = 2;");
        yield return Case("exponent-huge", "UPDATE records SET scale_exponent = 9000000000 WHERE append_index = 2;");
        // kind=1 enums
        yield return Case("availability-zero", "UPDATE records SET availability = 0 WHERE append_index = 2;");
        yield return Case("availability-five", "UPDATE records SET availability = 5 WHERE append_index = 2;");
        yield return Case("availability-negative", "UPDATE records SET availability = -1 WHERE append_index = 2;");
        yield return Case("availability-null", "UPDATE records SET availability = NULL WHERE append_index = 2;");
        yield return Case("availability-over-int32", "UPDATE records SET availability = 4294967297 WHERE append_index = 2;");
        yield return Case("validity-zero", "UPDATE records SET validity = 0 WHERE append_index = 3;");
        yield return Case("validity-six", "UPDATE records SET validity = 6 WHERE append_index = 3;");
        yield return Case("validity-null", "UPDATE records SET validity = NULL WHERE append_index = 3;");
        yield return Case("validity-over-int32", "UPDATE records SET validity = 4294967297 WHERE append_index = 3;");
        // kind=1 identifiers
        yield return Case("signal-null", "UPDATE records SET signal_id = NULL WHERE append_index = 2;");
        yield return Case("signal-empty", "UPDATE records SET signal_id = '' WHERE append_index = 2;");
        yield return Case("signal-whitespace", "UPDATE records SET signal_id = '   ' WHERE append_index = 2;");
        yield return Case("signal-space-inside", "UPDATE records SET signal_id = 'bad id' WHERE append_index = 2;");
        yield return Case("signal-non-ascii", "UPDATE records SET signal_id = 'sig' || char(233) WHERE append_index = 2;");
        yield return Case("signal-129-bytes", $"UPDATE records SET signal_id = '{Id129}' WHERE append_index = 2;");
        yield return Case("signal-embedded-nul", "UPDATE records SET signal_id = 'ab' || char(0) || 'cd' WHERE append_index = 2;");
        yield return Case("signal-invalid-utf8", "UPDATE records SET signal_id = CAST(x'6178FF79' AS TEXT) WHERE append_index = 2;");
        yield return Case("unit-empty", "UPDATE records SET unit = '' WHERE append_index = 2;");
        yield return Case("unit-bad-char", "UPDATE records SET unit = 'r p m' WHERE append_index = 2;");
        yield return Case("unit-129-bytes", $"UPDATE records SET unit = '{Id129}' WHERE append_index = 2;");
        // kind=2
        yield return Case("raw-format-null", "UPDATE records SET format_id = NULL WHERE append_index = 1;");
        yield return Case("raw-format-empty", "UPDATE records SET format_id = '' WHERE append_index = 1;");
        yield return Case("raw-format-bad-char", "UPDATE records SET format_id = 'raw v1' WHERE append_index = 1;");
        yield return Case("raw-format-129-bytes", $"UPDATE records SET format_id = '{Id129}' WHERE append_index = 1;");
        yield return Case("raw-bytes-null", "UPDATE records SET raw_bytes = NULL WHERE append_index = 1;");
        yield return Case("raw-bytes-65537", "UPDATE records SET raw_bytes = zeroblob(65537) WHERE append_index = 1;");
        yield return Case("raw-bytes-1MiB", "UPDATE records SET raw_bytes = zeroblob(1048576) WHERE append_index = 1;");
    }

    // Wrong storage classes are only expressible when the table is NOT STRICT (older/foreign/tampered files).
    private static IEnumerable<TestCaseData> MalformedNonStrictCases()
    {
        yield return Case("mantissa-text", "UPDATE records SET mantissa = 'abc' WHERE append_index = 2;");
        yield return Case("mantissa-real", "UPDATE records SET mantissa = 1.5 WHERE append_index = 2;");
        yield return Case("exponent-text", "UPDATE records SET scale_exponent = 'x' WHERE append_index = 2;");
        yield return Case("availability-text", "UPDATE records SET availability = 'one' WHERE append_index = 2;");
        yield return Case("validity-real", "UPDATE records SET validity = 1.5 WHERE append_index = 3;");
        yield return Case("signal-blob", "UPDATE records SET signal_id = x'656e67' WHERE append_index = 2;");
        yield return Case("raw-bytes-text", "UPDATE records SET raw_bytes = 'DEADBEEF' WHERE append_index = 1;");
        yield return Case("raw-bytes-integer", "UPDATE records SET raw_bytes = 7 WHERE append_index = 1;");
        yield return Case("format-blob", "UPDATE records SET format_id = x'726177' WHERE append_index = 1;");
    }

    private static TestCaseData Case(string name, string sql) => new TestCaseData(name, sql).SetName(name);

    [TestCaseSource(nameof(MalformedStrictCases))]
    public async Task InspectRejectsWhatDeepVerificationRejectsStrict(string name, string sql) =>
        await AssertInspectAndDeepAgreeOnRejectionAsync(name, sql, strict: true);

    [TestCaseSource(nameof(MalformedNonStrictCases))]
    public async Task InspectRejectsWhatDeepVerificationRejectsNonStrictStorage(string name, string sql) =>
        await AssertInspectAndDeepAgreeOnRejectionAsync(name, sql, strict: false);

    private static async Task AssertInspectAndDeepAgreeOnRejectionAsync(string name, string sql, bool strict)
    {
        using var workspace = new TempWorkspace($"ovl-f-s4-{name}");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath, strictRecords: strict);
        RawSqliteEvidenceFixture.Mutate(dbPath, sql);
        var store = new SqliteSessionStore(workspace.RootPath);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));

        // Deep verification (independent consumer path): must reject with InvalidDataException, never a raw
        // OverflowException/InvalidCastException. This establishes the case is genuinely malformed.
        Exception? deep = await CaptureDeepVerificationFailureAsync(store);
        Assert.That(deep, Is.Not.Null, $"[{name}] deep verification unexpectedly accepted the corrupt row.");
        Assert.That(deep, Is.InstanceOf<InvalidDataException>(), $"[{name}] deep verification failed with {deep!.GetType().Name}: {deep.Message}");

        // The defect: shallow inspection must not report this session as valid.
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(RawSqliteEvidenceFixture.SessionId), $"[{name}] InspectAsync accepted a row that deep verification rejects.");

        byte[] after = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        Assert.That(after, Is.EqualTo(before), "Read-only inspection must not mutate the database file.");
        Assert.That(File.Exists(dbPath + "-wal"), Is.False);
    }

    private static async Task<Exception?> CaptureDeepVerificationFailureAsync(SqliteSessionStore store)
    {
        try
        {
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(RawSqliteEvidenceFixture.SessionId);
            _ = await ReplayEngine.ReplayAsync(reader);
            return null;
        }
        catch (Exception ex)
        {
            return ex;
        }
    }

    [Test]
    [Category("Slow")]
    public async Task ValidRawFixtureAndBoundaryPayloadsPassInspectionAndDeepVerification()
    {
        // Boundary-valid shapes must still be accepted by BOTH paths (no regression on historical evidence).
        (string Name, string Sql)[] valid =
        [
            ("baseline", "SELECT 1;"),
            ("blob-exactly-65536", "UPDATE records SET raw_bytes = zeroblob(65536) WHERE append_index = 1;"),
            ("blob-empty", "UPDATE records SET raw_bytes = zeroblob(0) WHERE append_index = 1;"),
            ("exponent-18", "UPDATE records SET scale_exponent = 18 WHERE append_index = 2;"),
            ("exponent-minus-18", "UPDATE records SET scale_exponent = -18 WHERE append_index = 2;"),
            ("mantissa-extremes", "UPDATE records SET mantissa = -9223372036854775808 WHERE append_index = 2;"),
            ("identifier-128-bytes", $"UPDATE records SET signal_id = '{Id128}', unit = '{Id128}', format_id = '{Id128}' WHERE append_index IN (1, 2);"),
            ("identifier-charset", "UPDATE records SET signal_id = 'A.b_c:d/e-9' WHERE append_index = 2;"),
            ("unit-null", "UPDATE records SET unit = NULL WHERE append_index = 2;"),
            ("unknown-availability-valid", "UPDATE records SET availability = 3 WHERE append_index = 2;"),
            ("timeout-no-value", "UPDATE records SET validity = 5 WHERE append_index = 3;"),
            ("unsupported-missing", "UPDATE records SET availability = 2 WHERE append_index = 3;"),
            ("foreign-columns-ignored-by-all-consumers", "UPDATE records SET raw_bytes = x'01', format_id = 'x' WHERE append_index = 2;"),
        ];
        foreach ((string name, string sql) in valid)
        {
            using var workspace = new TempWorkspace($"ovl-f-s4-valid-{name}");
            string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath);
            RawSqliteEvidenceFixture.Mutate(dbPath, sql);
            var store = new SqliteSessionStore(workspace.RootPath);

            SessionInspectionSnapshot snap = await store.InspectAsync(RawSqliteEvidenceFixture.SessionId);
            Assert.That(snap.CommitCursor, Is.EqualTo(4), name);
            Assert.That(snap.ObservationCount, Is.EqualTo(4), name);
            await using ICommittedEvidenceReader reader = await store.OpenTerminalSnapshotAsync(RawSqliteEvidenceFixture.SessionId);
            ReplaySummary replay = await ReplayEngine.ReplayAsync(reader);
            Assert.That(replay.ObservationCount, Is.EqualTo(4), name);
        }
    }

    [Test]
    public async Task PartialRecordingSessionIsInspectableAndCorruptPayloadIsStillRejected()
    {
        using var workspace = new TempWorkspace("ovl-f-s4-partial");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath, terminal: false);
        var store = new SqliteSessionStore(workspace.RootPath);

        SessionInspectionSnapshot snap = await store.InspectAsync(RawSqliteEvidenceFixture.SessionId);
        Assert.That(snap.CommitCursor, Is.EqualTo(4));
        Assert.That(snap.RuntimeState, Is.EqualTo(RuntimeSessionState.Recording));

        RawSqliteEvidenceFixture.Mutate(dbPath, "UPDATE records SET format_id = NULL WHERE append_index = 4;");
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(RawSqliteEvidenceFixture.SessionId));
    }

    [Test]
    public async Task UncommittedTailRowsBeyondCursorAreNotInspectedForPayloadValidity()
    {
        // Rows past commit_cursor are rejected as excess by the existing structural check, independent of payload.
        using var workspace = new TempWorkspace("ovl-f-s4-tail");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath);
        RawSqliteEvidenceFixture.Mutate(dbPath, "INSERT INTO records (append_index, kind, segment_id, ticks) VALUES (5, 1, 1, 500);");
        var store = new SqliteSessionStore(workspace.RootPath);
        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(RawSqliteEvidenceFixture.SessionId));
        await Task.CompletedTask;
    }

    [Test]
    public async Task CorruptPayloadHiddenInUncheckpointedWalIsRejectedWhileWriterConnectionIsOpen()
    {
        using var workspace = new TempWorkspace("ovl-f-s4-wal");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath);
        var store = new SqliteSessionStore(workspace.RootPath);

        using SqliteConnection writer = RawSqliteEvidenceFixture.Open(dbPath, SqliteOpenMode.ReadWrite);
        RawSqliteEvidenceFixture.Exec(writer, "PRAGMA journal_mode = WAL;");
        RawSqliteEvidenceFixture.Exec(writer, "PRAGMA wal_autocheckpoint = 0;");

        // Active WAL reader holding an older snapshot must not block inspection.
        using SqliteConnection reader = RawSqliteEvidenceFixture.Open(dbPath, SqliteOpenMode.ReadOnly);
        RawSqliteEvidenceFixture.Exec(reader, "BEGIN;");
        using (SqliteCommand c = reader.CreateCommand())
        {
            c.CommandText = "SELECT COUNT(*) FROM records;";
            Assert.That(Convert.ToInt64(c.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture), Is.EqualTo(4));
        }

        Assert.That((await store.InspectAsync(RawSqliteEvidenceFixture.SessionId)).CommitCursor, Is.EqualTo(4));

        RawSqliteEvidenceFixture.Exec(writer, "UPDATE records SET raw_bytes = zeroblob(70000) WHERE append_index = 1;");
        Assert.That(new FileInfo(dbPath + "-wal").Length, Is.GreaterThan(0), "Corruption must live only in the WAL for this test.");

        Assert.ThrowsAsync<InvalidDataException>(async () => await store.InspectAsync(RawSqliteEvidenceFixture.SessionId));
        // The pre-existing reader snapshot is unaffected.
        RawSqliteEvidenceFixture.Exec(reader, "COMMIT;");
    }

    [Test]
    public async Task PreCancelledInspectionThrowsCancellationAndLeavesDatabaseUntouched()
    {
        using var workspace = new TempWorkspace("ovl-f-s4-cancel");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath);
        var store = new SqliteSessionStore(workspace.RootPath);
        byte[] before = SHA256.HashData(await File.ReadAllBytesAsync(dbPath));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => store.InspectAsync(RawSqliteEvidenceFixture.SessionId, cts.Token).AsTask());
        Assert.That(SHA256.HashData(await File.ReadAllBytesAsync(dbPath)), Is.EqualTo(before));
    }

    [Test]
    public async Task OversizedBlobIsRejectedWithoutMaterializingItInManagedMemory()
    {
        using var workspace = new TempWorkspace("ovl-f-s4-oversize");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath);
        // 32 MiB blob; checking length via SQL must not allocate anything near that on the managed heap.
        RawSqliteEvidenceFixture.Mutate(dbPath, "UPDATE records SET raw_bytes = zeroblob(33554432) WHERE append_index = 1;");
        var store = new SqliteSessionStore(workspace.RootPath);
        _ = await Task.Run(() => 0); // normalize async context
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        InvalidDataException? ex = null;
        try
        {
            _ = await store.InspectAsync(RawSqliteEvidenceFixture.SessionId);
        }
        catch (InvalidDataException e)
        {
            ex = e;
        }

        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocBefore;
        Assert.That(ex, Is.Not.Null, "32 MiB raw blob must be rejected by inspection.");
        Assert.That(allocated, Is.LessThan(4L * 1024 * 1024), $"Inspection allocated {allocated} bytes; blob must not be materialized.");
    }

    [Test]
    public async Task InspectionRunsConsistentlyWhileRecordingIsInFlight()
    {
        using var workspace = new TempWorkspace("ovl-f-s4-concurrent");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath, terminal: false);
        var store = new SqliteSessionStore(workspace.RootPath);
        using SqliteConnection writer = RawSqliteEvidenceFixture.Open(dbPath, SqliteOpenMode.ReadWrite);
        RawSqliteEvidenceFixture.Exec(writer, "PRAGMA journal_mode = WAL;");

        using var stop = new CancellationTokenSource();
        long committed = 4;
        Task writerTask = Task.Run(() =>
        {
            long next = 5;
            while (!stop.IsCancellationRequested && next < 400)
            {
                // Same transaction shape as the production writer: append rows + advance cursor atomically.
                using SqliteTransaction tx = writer.BeginTransaction();
                using SqliteCommand cmd = writer.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"INSERT INTO records (append_index, kind, segment_id, ticks, channel, source_seq, format_id, raw_bytes) VALUES ({next}, 2, 1, {next * 100}, 'sim/ch', {next}, 'raw-v1', x'AA'); UPDATE session SET commit_cursor = {next};";
                cmd.ExecuteNonQuery();
                tx.Commit();
                Volatile.Write(ref committed, next);
                next++;
            }
        });

        try
        {
            for (int i = 0; i < 40; i++)
            {
                long floor = Volatile.Read(ref committed);
                SessionInspectionSnapshot snap = await store.InspectAsync(RawSqliteEvidenceFixture.SessionId);
                Assert.That(snap.CommitCursor, Is.GreaterThanOrEqualTo(floor).And.GreaterThanOrEqualTo(4));
                Assert.That(snap.ObservationCount, Is.EqualTo(snap.CommitCursor), "Each snapshot must be internally consistent.");
            }
        }
        finally
        {
            await stop.CancelAsync();
            await writerTask;
        }
    }
}
