using Microsoft.Data.Sqlite;

namespace OpenVehicleLab.Storage.Sqlite;

internal static class SqliteSchema
{
    public const string SupportedSchemaVersion = "1.0";
    public const string SupportedCanonicalVersion = "OVL-CANON-1";
    public const string CreateTablesSql = """
        CREATE TABLE metadata (
            key   TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) STRICT;

        CREATE TABLE session (
            id                      TEXT PRIMARY KEY,
            schema_version          TEXT NOT NULL,
            origin                  INTEGER NOT NULL,
            acquisition_method      INTEGER NOT NULL,
            provenance_verification INTEGER NOT NULL,
            source_id               TEXT NOT NULL,
            source_version          TEXT NOT NULL,
            generator_id            TEXT,
            generator_version       TEXT,
            scenario_id             TEXT,
            scenario_version        TEXT,
            scenario_content_hash   TEXT,
            seed_u64                TEXT,
            created_utc             TEXT NOT NULL,
            runtime_state           INTEGER NOT NULL,
            operational_outcome     INTEGER,
            completeness            INTEGER NOT NULL,
            completeness_reasons    TEXT NOT NULL,
            commit_cursor           INTEGER NOT NULL DEFAULT 0 CHECK (commit_cursor >= 0),
            settings_json           TEXT NOT NULL
        ) STRICT;

        CREATE TABLE clock_segments (
            segment_id             INTEGER PRIMARY KEY CHECK (segment_id > 0),
            source_id              TEXT NOT NULL,
            clock_kind             TEXT NOT NULL,
            tick_frequency_hz      INTEGER NOT NULL CHECK (tick_frequency_hz > 0),
            boot_id                TEXT,
            resolution_ticks       INTEGER CHECK (resolution_ticks IS NULL OR resolution_ticks > 0),
            mapping_uncertainty_ns INTEGER CHECK (mapping_uncertainty_ns IS NULL OR mapping_uncertainty_ns >= 0),
            started_at_append      INTEGER NOT NULL CHECK (started_at_append >= 0)
        ) STRICT;

        CREATE TABLE records (
            append_index    INTEGER PRIMARY KEY CHECK (append_index > 0),
            kind            INTEGER NOT NULL,
            segment_id      INTEGER NOT NULL REFERENCES clock_segments(segment_id),
            ticks           INTEGER NOT NULL,
            channel         TEXT,
            source_seq      INTEGER,
            signal_id       TEXT,
            availability    INTEGER,
            validity        INTEGER,
            unit            TEXT,
            mantissa        INTEGER,
            scale_exponent  INTEGER,
            format_id       TEXT,
            raw_bytes       BLOB,
            quality_kind    INTEGER,
            quality_stage   TEXT,
            known_count     INTEGER,
            seq_start       INTEGER,
            seq_end         INTEGER
        ) STRICT;

        CREATE INDEX ix_records_segment_ticks ON records(segment_id, ticks);
        """;

    public static string ConfigureWriteConnection(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, "PRAGMA foreign_keys = ON;");
        ExecuteNonQuery(connection, "PRAGMA busy_timeout = 5000;");
        string effectiveJournalMode = ExecuteScalarString(connection, "PRAGMA journal_mode = WAL;");
        if (!string.Equals(effectiveJournalMode, "wal", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"SQLite journal_mode PRAGMA expected 'wal', got '{effectiveJournalMode}'."
            );
        }

        ExecuteNonQuery(connection, "PRAGMA synchronous = FULL;");
        long foreignKeys = ExecuteScalarInt64(connection, "PRAGMA foreign_keys;");
        if (foreignKeys != 1)
        {
            throw new InvalidOperationException("SQLite foreign_keys PRAGMA failed to enable.");
        }

        long synchronous = ExecuteScalarInt64(connection, "PRAGMA synchronous;");
        if (synchronous != 2) // 2 = FULL
        {
            throw new InvalidOperationException(
                $"SQLite synchronous PRAGMA expected FULL (2), got {synchronous}."
            );
        }

        return effectiveJournalMode;
    }

    public static void ConfigureReadConnection(SqliteConnection connection)
    {
        ExecuteNonQuery(connection, "PRAGMA foreign_keys = ON;");
        ExecuteNonQuery(connection, "PRAGMA busy_timeout = 5000;");
    }

    private static void ExecuteNonQuery(SqliteConnection connection, string sql)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string ExecuteScalarString(SqliteConnection connection, string sql)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(
                cmd.ExecuteScalar(),
                System.Globalization.CultureInfo.InvariantCulture
            ) ?? string.Empty;
    }

    private static long ExecuteScalarInt64(SqliteConnection connection, string sql)
    {
        using SqliteCommand cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(
            cmd.ExecuteScalar(),
            System.Globalization.CultureInfo.InvariantCulture
        );
    }
}
