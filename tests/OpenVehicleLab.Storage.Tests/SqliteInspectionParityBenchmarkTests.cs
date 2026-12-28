using System.Diagnostics;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// In-process, interleaved A/B of the committed-record aggregate (Query 2) before vs after F-S4, plus the
/// rejected alternative (managed row scan reusing Core constructors). Interleaving cancels machine noise that
/// separate before/after runs cannot. Run on demand only.
/// </summary>
[TestFixture]
[Explicit("Performance benchmark; run locally on demand, not in default CI.")]
public sealed class SqliteInspectionParityBenchmarkTests
{
    private const string OldAggregate = """
        SELECT COUNT(*),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind IN (1, 2) THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 3 THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) != 'integer' OR kind NOT IN (1, 2, 3) THEN 1 ELSE 0 END), 0)
        FROM records WHERE append_index >= 1 AND append_index <= @c;
        """;

    private static readonly string NewAggregate = $"""
        SELECT COUNT(*),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind IN (1, 2) THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 3 THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) != 'integer' OR kind NOT IN (1, 2, 3) THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 1 AND {SqliteSessionIntegrityValidator.PayloadColumnPredicates.InvalidSample} THEN 1 ELSE 0 END), 0),
            COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 2 AND {SqliteSessionIntegrityValidator.PayloadColumnPredicates.InvalidRaw} THEN 1 ELSE 0 END), 0)
        FROM records WHERE append_index >= 1 AND append_index <= @c;
        """;

    private static readonly string[] DistinctQueries =
    [
        "SELECT DISTINCT signal_id, unit FROM records WHERE append_index >= 1 AND append_index <= @c AND kind = 1;",
        "SELECT DISTINCT format_id FROM records WHERE append_index >= 1 AND append_index <= @c AND kind = 2;",
    ];

    private const string ManagedScan = """
        SELECT kind, signal_id, availability, validity, unit, mantissa, scale_exponent, format_id, LENGTH(raw_bytes)
        FROM records WHERE append_index >= 1 AND append_index <= @c ORDER BY append_index;
        """;

    [TestCase(25_000, 8, "samples-30pct")]
    [TestCase(25_000, 4096, "samples-30pct")]
    [TestCase(100_000, 8, "samples-30pct")]
    public void MeasureAggregateCostBeforeAfterAndManagedScanAlternative(int rows, int rawBytes, string mix)
    {
        using var workspace = new TempWorkspace("ovl-f-s4-bench");
        string dbPath = RawSqliteEvidenceFixture.CreateWorkspaceDatabase(workspace.RootPath, recordCount: 0);
        using (SqliteConnection w = RawSqliteEvidenceFixture.Open(dbPath, SqliteOpenMode.ReadWrite))
        {
            using SqliteTransaction tx = w.BeginTransaction();
            using SqliteCommand cmd = w.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {rows})
                INSERT INTO records (append_index, kind, segment_id, ticks, channel, source_seq, signal_id, availability, validity, unit, mantissa, scale_exponent, format_id, raw_bytes)
                SELECT i, CASE WHEN i % 10 < 3 THEN 1 ELSE 2 END, 1, i * 100, 'sim/ch', i,
                       CASE WHEN i % 10 < 3 THEN 'engine.rpm' END, CASE WHEN i % 10 < 3 THEN 1 END, CASE WHEN i % 10 < 3 THEN 1 END,
                       CASE WHEN i % 10 < 3 THEN 'rpm' END, CASE WHEN i % 10 < 3 THEN i END, CASE WHEN i % 10 < 3 THEN -2 END,
                       CASE WHEN i % 10 >= 3 THEN 'raw-v1' END, CASE WHEN i % 10 >= 3 THEN zeroblob({rawBytes}) END
                FROM n;
                UPDATE session SET commit_cursor = {rows};
                """;
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        using SqliteConnection conn = RawSqliteEvidenceFixture.Open(dbPath, SqliteOpenMode.ReadOnly);
        using SqliteTransaction rtx = conn.BeginTransaction();
        SessionRow sessionRow = SqliteSessionIntegrityValidator.ReadAndValidateSessionRow(conn, rtx, RawSqliteEvidenceFixture.SessionId, "1.0");
        var oldT = new List<double>();
        var newT = new List<double>();
        var mgdT = new List<double>();

        long oldA = 0, newA = 0, mgdA = 0;
        const int Warmup = 5, Iter = 30;
        for (int i = 0; i < Warmup + Iter; i++)
        {
            (double t, long a) o = Time(() => RunAggregate(conn, rtx, OldAggregate, rows));
            (double t, long a) n = Time(() => { RunAggregate(conn, rtx, NewAggregate, rows); RunDistinct(conn, rtx, rows); });
            (double t, long a) m = Time(() => RunManaged(conn, rtx, rows));
            if (i >= Warmup)
            {
                oldT.Add(o.t); newT.Add(n.t); mgdT.Add(m.t);
                oldA += o.a; newA += n.a; mgdA += m.a;
            }
        }

        TestContext.Out.WriteLine(
            $"AGG_BENCH rows={rows} raw_bytes={rawBytes} mix={mix} n={Iter} | old p50={P(oldT, .5):F2} p95={P(oldT, .95):F2} alloc={oldA / Iter} | new p50={P(newT, .5):F2} p95={P(newT, .95):F2} alloc={newA / Iter} | managed-scan p50={P(mgdT, .5):F2} p95={P(mgdT, .95):F2} alloc={mgdA / Iter} | new/old p50={P(newT, .5) / P(oldT, .5):F2}x"
        );
    }

    private static void RunAggregate(SqliteConnection c, SqliteTransaction tx, string sql, int rows)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.Parameters.AddWithValue("@c", rows);
        using SqliteDataReader r = cmd.ExecuteReader();
        Assert.That(r.Read(), Is.True);
        Assert.That(r.GetInt64(0), Is.EqualTo(rows));
        if (r.FieldCount > 4)
        {
            Assert.That(r.GetInt64(4) + r.GetInt64(5), Is.Zero);
        }
    }

    private static void RunDistinct(SqliteConnection c, SqliteTransaction tx, int rows)
    {
        foreach (string sql in DistinctQueries)
        {
            using SqliteCommand cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("@c", rows);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                _ = OwnedBytes.CopyFrom(r.GetString(0), ReadOnlySpan<byte>.Empty);
            }
        }
    }

    private static void RunManaged(SqliteConnection c, SqliteTransaction tx, int rows)
    {
        using SqliteCommand cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = ManagedScan;
        cmd.Parameters.AddWithValue("@c", rows);
        using SqliteDataReader r = cmd.ExecuteReader();
        long seen = 0;
        while (r.Read())
        {
            seen++;
            if (r.GetInt32(0) == 1)
            {
                FixedPointValue? v = r.IsDBNull(5) ? null : new FixedPointValue(r.GetInt64(5), (sbyte)r.GetInt64(6));
                _ = new SampleMeasurement(r.GetString(1), (CapabilityAvailability)r.GetInt32(2), (SampleValidity)r.GetInt32(3), r.IsDBNull(4) ? null : r.GetString(4), v);
            }
            else
            {
                if (r.GetInt64(8) > EvidenceLimits.MaxRawPayloadBytes)
                {
                    throw new InvalidDataException("too big");
                }

                _ = OwnedBytes.CopyFrom(r.GetString(7), ReadOnlySpan<byte>.Empty);
            }
        }

        Assert.That(seen, Is.EqualTo(rows));
    }

    private static (double, long) Time(Action a)
    {
        long b = GC.GetAllocatedBytesForCurrentThread();
        long s = Stopwatch.GetTimestamp();
        a();
        double ms = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
        return (ms, GC.GetAllocatedBytesForCurrentThread() - b);
    }

    private static double P(List<double> v, double p)
    {
        double[] s = [.. v];
        Array.Sort(s);
        return s[Math.Clamp((int)Math.Ceiling(p * s.Length) - 1, 0, s.Length - 1)];
    }
}
