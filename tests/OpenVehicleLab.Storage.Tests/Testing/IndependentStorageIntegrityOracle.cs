using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace OpenVehicleLab.Storage.Tests;

/// <summary>
/// Standalone raw-SQLite integrity oracle that verifies a persisted session database
/// independently of <c>SqliteSessionIntegrityValidator</c> and <c>SessionIntegrityRules</c>.
/// Reads every committed record sequentially in memory to cross-check SQL aggregates.
/// </summary>
internal static class IndependentStorageIntegrityOracle
{
    public static OracleIntegrityReport Verify(string dbPath, string sessionId)
    {
        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };
            using var conn = new SqliteConnection(csb.ToString());
            conn.Open();
            using SqliteTransaction tx = conn.BeginTransaction();

            // 1. Metadata versions
            string? schemaVersion = QueryScalarString(conn, tx, "SELECT value FROM metadata WHERE key = 'schema_version';");
            if (!string.Equals(schemaVersion, "1.0", StringComparison.Ordinal))
            {
                return Fail($"schema_version mismatch: '{schemaVersion ?? "<null>"}'");
            }

            string? canonicalVersion = QueryScalarString(conn, tx, "SELECT value FROM metadata WHERE key = 'canonical_version';");
            if (!string.Equals(canonicalVersion, "OVL-CANON-1", StringComparison.Ordinal))
            {
                return Fail($"canonical_version mismatch: '{canonicalVersion ?? "<null>"}'");
            }

            // 2. Session row
            using SqliteCommand sCmd = conn.CreateCommand();
            sCmd.Transaction = tx;
            sCmd.CommandText = """
                SELECT schema_version, origin, acquisition_method, provenance_verification,
                       source_id, source_version, seed_u64, created_utc,
                       runtime_state, operational_outcome, completeness, completeness_reasons, commit_cursor
                FROM session WHERE id = @id;
                """;
            sCmd.Parameters.AddWithValue("@id", sessionId);
            using SqliteDataReader sr = sCmd.ExecuteReader();
            if (!sr.Read())
            {
                return Fail("missing session row");
            }

            if (sr.IsDBNull(0) || !string.Equals(sr.GetString(0), "1.0", StringComparison.Ordinal))
            {
                return Fail("session.schema_version mismatch");
            }

            if (sr.IsDBNull(1) || sr.GetInt64(1) is < 1 or > 3)
            {
                return Fail("invalid origin");
            }

            if (sr.IsDBNull(2) || sr.GetInt64(2) is < 1 or > 3)
            {
                return Fail("invalid acquisition_method");
            }

            if (sr.IsDBNull(3) || sr.GetInt64(3) is < 0 or > 2)
            {
                return Fail("invalid provenance_verification");
            }

            if (sr.IsDBNull(4) || string.IsNullOrWhiteSpace(sr.GetString(4)) || sr.IsDBNull(5) || string.IsNullOrWhiteSpace(sr.GetString(5)))
            {
                return Fail("invalid source_id or source_version");
            }

            if (!sr.IsDBNull(6) && !ulong.TryParse(sr.GetString(6), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            {
                return Fail("invalid seed_u64");
            }

            if (sr.IsDBNull(7) || !DateTimeOffset.TryParse(sr.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _))
            {
                return Fail("invalid created_utc");
            }

            if (sr.IsDBNull(8) || sr.GetInt64(8) is < 1 or > 5)
            {
                return Fail("invalid runtime_state");
            }

            long runtimeState = sr.GetInt64(8);
            long? outcome = sr.IsDBNull(9) ? null : sr.GetInt64(9);
            if (outcome.HasValue && outcome.Value is < 1 or > 5)
            {
                return Fail("invalid operational_outcome");
            }

            if (sr.IsDBNull(10) || sr.GetInt64(10) is < 1 or > 2)
            {
                return Fail("invalid completeness");
            }

            long completeness = sr.GetInt64(10);
            if (sr.IsDBNull(11))
            {
                return Fail("null completeness_reasons");
            }

            var reasons = new List<string>();
            using (JsonDocument doc = JsonDocument.Parse(sr.GetString(11)))
            {
                if (doc.RootElement.ValueKind != JsonValueKind.Array)
                {
                    return Fail("completeness_reasons not JSON array");
                }

                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonElement el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.String)
                    {
                        return Fail("reason element not string");
                    }

                    string? text = el.GetString();
                    if (string.IsNullOrWhiteSpace(text) || text.Length > 128 || !seen.Add(text))
                    {
                        return Fail("invalid or duplicate reason");
                    }

                    foreach (char c in text)
                    {
                        if (!((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c is '.' or '_' or ':' or '/' or '-'))
                        {
                            return Fail("reason disallowed character");
                        }
                    }

                    reasons.Add(text);
                }

                if (reasons.Count > 64)
                {
                    return Fail("too many reasons");
                }
            }

            if (sr.IsDBNull(12))
            {
                return Fail("null commit_cursor");
            }

            long commitCursor = sr.GetInt64(12);
            if (commitCursor < 0)
            {
                return Fail("negative commit_cursor");
            }

            if (runtimeState is 1 or 2 or 3 && (outcome.HasValue || completeness != 2))
            {
                return Fail("non-terminal contradiction");
            }

            if (runtimeState == 4 && !outcome.HasValue)
            {
                return Fail("finalized missing outcome");
            }

            if (runtimeState == 5 && completeness != 2)
            {
                return Fail("faulted marked complete");
            }

            // 3. Clock segments
            var segmentStarts = new Dictionary<int, long>();
            using (SqliteCommand segCmd = conn.CreateCommand())
            {
                segCmd.Transaction = tx;
                segCmd.CommandText = "SELECT segment_id, source_id, clock_kind, tick_frequency_hz, started_at_append FROM clock_segments ORDER BY segment_id ASC;";
                using SqliteDataReader cr = segCmd.ExecuteReader();
                while (cr.Read())
                {
                    int segId = cr.GetInt32(0);
                    string segSource = cr.GetString(1);
                    string segClock = cr.GetString(2);
                    long freq = cr.GetInt64(3);
                    long startedAt = cr.GetInt64(4);
                    if (segId <= 0 || string.IsNullOrWhiteSpace(segSource) || string.IsNullOrWhiteSpace(segClock) || freq <= 0 || startedAt < 0 || startedAt > commitCursor)
                    {
                        return Fail("invalid clock segment");
                    }

                    if (!segmentStarts.TryAdd(segId, startedAt))
                    {
                        return Fail("duplicate segment id");
                    }
                }
            }

            if (segmentStarts.Count > 1024)
            {
                return Fail("too many segments");
            }

            // 4. Sequential scan of ALL records to independently verify contiguity 1..commitCursor
            long expectedAppend = 1;
            int obsCount = 0;
            int qualCount = 0;
            long knownLost = 0;
            bool hasUnknown = reasons.Contains("UnknownTail", StringComparer.Ordinal) || reasons.Contains("UnknownSourceLoss", StringComparer.Ordinal);
            bool hasLossEvent = false;

            using (SqliteCommand rCmd = conn.CreateCommand())
            {
                rCmd.Transaction = tx;
                rCmd.CommandText = """
                    SELECT append_index, kind, segment_id, ticks, quality_kind, quality_stage, known_count, seq_start, seq_end
                    FROM records
                    ORDER BY append_index ASC;
                    """;
                using SqliteDataReader rr = rCmd.ExecuteReader();
                while (rr.Read())
                {
                    long appendIndex = rr.GetInt64(0);
                    if (appendIndex != expectedAppend)
                    {
                        return Fail($"non-contiguous or out-of-range append_index {appendIndex}, expected {expectedAppend}");
                    }

                    if (appendIndex > commitCursor)
                    {
                        return Fail($"record {appendIndex} exceeds commit_cursor {commitCursor}");
                    }

                    expectedAppend++;

                    if (rr.IsDBNull(1) || rr.IsDBNull(2) || rr.IsDBNull(3))
                    {
                        return Fail("null record envelope column");
                    }

                    long kind = rr.GetInt64(1);
                    int segId = rr.GetInt32(2);
                    if (!segmentStarts.TryGetValue(segId, out long segStart) || appendIndex <= segStart)
                    {
                        return Fail($"invalid segment reference at {appendIndex}");
                    }

                    if (kind is 1 or 2)
                    {
                        obsCount++;
                    }
                    else if (kind == 3)
                    {
                        qualCount++;
                        if (rr.IsDBNull(4) || rr.IsDBNull(5))
                        {
                            return Fail("missing quality_kind or quality_stage");
                        }

                        long qKind = rr.GetInt64(4);
                        string stage = rr.GetString(5);
                        if (qKind is < 1 or > 5 || string.IsNullOrWhiteSpace(stage))
                        {
                            return Fail("invalid quality kind/stage");
                        }

                        long? kCount = rr.IsDBNull(6) ? null : rr.GetInt64(6);
                        long? sStart = rr.IsDBNull(7) ? null : rr.GetInt64(7);
                        long? sEnd = rr.IsDBNull(8) ? null : rr.GetInt64(8);
                        if (kCount is < 0 || (sStart.HasValue && sEnd.HasValue && sEnd.Value < sStart.Value))
                        {
                            return Fail("invalid quality bounds");
                        }

                        if (qKind == 1)
                        {
                            if (kCount is null or <= 0)
                            {
                                return Fail("KnownGap without positive count");
                            }

                            if (sStart.HasValue && sEnd.HasValue && (sEnd.Value - sStart.Value + 1) != kCount.Value)
                            {
                                return Fail("KnownGap range mismatch");
                            }

                            hasLossEvent = true;
                            if (kCount.Value > long.MaxValue - knownLost)
                            {
                                hasUnknown = true;
                            }
                            else
                            {
                                knownLost += kCount.Value;
                            }
                        }
                        else if (qKind == 2)
                        {
                            if (kCount.HasValue)
                            {
                                return Fail("UnknownGap with known_count");
                            }

                            hasLossEvent = true;
                            hasUnknown = true;
                        }
                        else if (qKind == 5)
                        {
                            hasLossEvent = true;
                            if (kCount.HasValue)
                            {
                                if (kCount.Value > long.MaxValue - knownLost)
                                {
                                    hasUnknown = true;
                                }
                                else
                                {
                                    knownLost += kCount.Value;
                                }
                            }
                            else
                            {
                                hasUnknown = true;
                            }
                        }
                    }
                    else
                    {
                        return Fail($"invalid record kind {kind}");
                    }
                }
            }

            if (expectedAppend - 1 != commitCursor)
            {
                return Fail($"record count {expectedAppend - 1} != commit_cursor {commitCursor}");
            }

            if (completeness == 1 && (runtimeState != 4 || outcome != 1 || reasons.Count > 0 || hasLossEvent))
            {
                return Fail("contradictory Complete status");
            }

            return new OracleIntegrityReport(
                true,
                null,
                commitCursor,
                obsCount,
                qualCount,
                segmentStarts.Count,
                knownLost,
                hasUnknown
            );
        }
        catch (Exception ex) when (ex is SqliteException or JsonException or InvalidCastException or FormatException or OverflowException)
        {
            return Fail(ex.Message);
        }
    }

    private static string? QueryScalarString(SqliteConnection conn, SqliteTransaction tx, string sql)
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        object? raw = cmd.ExecuteScalar();
        return raw is null or DBNull ? null : Convert.ToString(raw, CultureInfo.InvariantCulture);
    }

    private static OracleIntegrityReport Fail(string reason) =>
        new(false, reason, 0, 0, 0, 0, 0, false);
}
