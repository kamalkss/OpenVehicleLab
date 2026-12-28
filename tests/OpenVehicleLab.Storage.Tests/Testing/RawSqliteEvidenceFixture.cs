using Microsoft.Data.Sqlite;
using OpenVehicleLab.Storage.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// Builds a session database using ONLY raw SQL and a hand-written copy of the on-disk schema
/// (independent of <c>SqliteSchema</c> and of the production writer), so inspection tests do not
/// share assumptions with the code under test.
/// Layout: 1 clock segment (id 1, started_at_append 0); records 1..N cycle through
/// [RawBytes, Valid sample, Missing sample, RawBytes].
/// </summary>
internal static class RawSqliteEvidenceFixture
{
    public const string SessionId = "raw-fixture";

    public static string CreateWorkspaceDatabase(
        string workspaceRoot,
        string sessionId = SessionId,
        int recordCount = 4,
        bool strictRecords = true,
        bool terminal = true
    )
    {
        string dbPath = WorkspacePaths.GetDatabasePath(workspaceRoot, sessionId);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using SqliteConnection conn = Open(dbPath, SqliteOpenMode.ReadWriteCreate);
        string strict = strictRecords ? "STRICT" : string.Empty;
        Exec(
            conn,
            $"""
            CREATE TABLE metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL) STRICT;
            CREATE TABLE session (
                id TEXT PRIMARY KEY, schema_version TEXT NOT NULL, origin INTEGER NOT NULL,
                acquisition_method INTEGER NOT NULL, provenance_verification INTEGER NOT NULL,
                source_id TEXT NOT NULL, source_version TEXT NOT NULL,
                generator_id TEXT, generator_version TEXT, scenario_id TEXT, scenario_version TEXT,
                scenario_content_hash TEXT, seed_u64 TEXT, created_utc TEXT NOT NULL,
                runtime_state INTEGER NOT NULL, operational_outcome INTEGER,
                completeness INTEGER NOT NULL, completeness_reasons TEXT NOT NULL,
                commit_cursor INTEGER NOT NULL DEFAULT 0 CHECK (commit_cursor >= 0),
                settings_json TEXT NOT NULL) STRICT;
            CREATE TABLE clock_segments (
                segment_id INTEGER PRIMARY KEY CHECK (segment_id > 0), source_id TEXT NOT NULL,
                clock_kind TEXT NOT NULL, tick_frequency_hz INTEGER NOT NULL CHECK (tick_frequency_hz > 0),
                boot_id TEXT, resolution_ticks INTEGER, mapping_uncertainty_ns INTEGER,
                started_at_append INTEGER NOT NULL CHECK (started_at_append >= 0)) STRICT;
            CREATE TABLE records (
                append_index INTEGER PRIMARY KEY CHECK (append_index > 0), kind INTEGER NOT NULL,
                segment_id INTEGER NOT NULL REFERENCES clock_segments(segment_id), ticks INTEGER NOT NULL,
                channel TEXT, source_seq INTEGER, signal_id TEXT, availability INTEGER, validity INTEGER,
                unit TEXT, mantissa INTEGER, scale_exponent INTEGER, format_id TEXT, raw_bytes BLOB,
                quality_kind INTEGER, quality_stage TEXT, known_count INTEGER, seq_start INTEGER,
                seq_end INTEGER) {strict};
            CREATE INDEX ix_records_segment_ticks ON records(segment_id, ticks);
            INSERT INTO metadata VALUES ('schema_version', '1.0'), ('canonical_version', 'OVL-CANON-1');
            INSERT INTO clock_segments VALUES (1, 'ovl-sim', 'synthetic-monotonic', 1000, NULL, NULL, NULL, 0);
            """
        );
        string state = terminal
            ? "4, 1, 1, '[]'" // Finalized, StoppedNormally, Complete
            : "2, NULL, 2, '[\"NotFinalized\"]'"; // Recording, no outcome, Incomplete
        Exec(
            conn,
            $"""
            INSERT INTO session VALUES ('{sessionId}', '1.0', 1, 1, 1, 'ovl-sim', '1.0.0', 'ovl-sim', '1.0.0',
                'raw-fixture', '1.0', NULL, '7', '2026-01-01T00:00:00.0000000+00:00',
                {state}, {recordCount}, '[]');
            """
        );
        for (int i = 1; i <= recordCount; i++)
        {
            switch (i % 4)
            {
                case 2: // Valid sample, 12345 * 10^-2
                    Exec(conn, $"INSERT INTO records (append_index, kind, segment_id, ticks, channel, source_seq, signal_id, availability, validity, unit, mantissa, scale_exponent) VALUES ({i}, 1, 1, {i * 100}, 'sim/ch', {i}, 'engine.rpm', 1, 1, 'rpm', 12345, -2);");
                    break;
                case 3: // Missing sample, no value
                    Exec(conn, $"INSERT INTO records (append_index, kind, segment_id, ticks, channel, source_seq, signal_id, availability, validity) VALUES ({i}, 1, 1, {i * 100}, 'sim/ch', {i}, 'engine.temp', 1, 2);");
                    break;
                default: // Raw bytes
                    Exec(conn, $"INSERT INTO records (append_index, kind, segment_id, ticks, channel, source_seq, format_id, raw_bytes) VALUES ({i}, 2, 1, {i * 100}, 'sim/ch', {i}, 'raw-v1', x'DEADBEEF');");
                    break;
            }
        }

        return dbPath;
    }

    public static void Mutate(string dbPath, string sql)
    {
        using SqliteConnection conn = Open(dbPath, SqliteOpenMode.ReadWrite);
        Exec(conn, sql);
        Exec(conn, "PRAGMA wal_checkpoint(TRUNCATE);");
    }

    public static SqliteConnection Open(string dbPath, SqliteOpenMode mode)
    {
        var csb = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = mode,
            Pooling = false,
        };
        var conn = new SqliteConnection(csb.ToString());
        conn.Open();
        return conn;
    }

    public static void Exec(SqliteConnection conn, string sql)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
