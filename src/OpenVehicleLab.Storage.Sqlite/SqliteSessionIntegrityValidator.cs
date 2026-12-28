using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using OpenVehicleLab.Core.Acquisition;
using OpenVehicleLab.Core.Assembly;
using OpenVehicleLab.Core.Evidence;
using OpenVehicleLab.Core.Quality;
using OpenVehicleLab.Core.Recording;
using OpenVehicleLab.Core.Time;

namespace OpenVehicleLab.Storage.Sqlite;

/// <summary>
/// Shared read-only SQLite session validation used by inspection, crash-recovery preflight,
/// and terminal snapshot opening to enforce identical integrity and completeness invariants.
/// </summary>
internal static class SqliteSessionIntegrityValidator
{
    public static ValidatedMetadataVersions ValidateSupportedMetadata(
        SqliteConnection conn,
        SqliteTransaction tx
    )
    {
        string schemaVersion = ReadRequiredMetadata(conn, tx, "schema_version");
        if (!string.Equals(schemaVersion, SqliteSchema.SupportedSchemaVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Unsupported SQLite schema_version '{schemaVersion}'. Expected '{SqliteSchema.SupportedSchemaVersion}'."
            );
        }

        string canonicalVersion = ReadRequiredMetadata(conn, tx, "canonical_version");
        if (!string.Equals(canonicalVersion, SqliteSchema.SupportedCanonicalVersion, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Unsupported canonical_version '{canonicalVersion}'. Expected '{SqliteSchema.SupportedCanonicalVersion}'."
            );
        }

        return new ValidatedMetadataVersions(schemaVersion, canonicalVersion);
    }

    public static SessionRow ReadAndValidateSessionRow(
        SqliteConnection conn,
        SqliteTransaction tx,
        string expectedSessionId,
        string expectedSchemaVersion
    )
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT id, schema_version, origin, acquisition_method, provenance_verification,
                   source_id, source_version, generator_id, generator_version,
                   scenario_id, scenario_version, scenario_content_hash, seed_u64,
                   created_utc, runtime_state, operational_outcome, completeness,
                   completeness_reasons, commit_cursor
            FROM session
            WHERE id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", expectedSessionId);
        using SqliteDataReader r = cmd.ExecuteReader();
        if (!r.Read())
        {
            throw new InvalidDataException(
                $"Session row '{expectedSessionId}' not found in database."
            );
        }

        try
        {
            string sessionId = ReadRequiredString(r, 0, "session.id", expectedSessionId);
            if (!string.Equals(sessionId, expectedSessionId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Session row id '{sessionId}' does not match requested session '{expectedSessionId}'."
                );
            }
            string sessionSchemaVersion = ReadRequiredString(
                r,
                1,
                "session.schema_version",
                expectedSessionId
            );
            if (!string.Equals(sessionSchemaVersion, expectedSchemaVersion, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Session schema_version '{sessionSchemaVersion}' disagrees with metadata schema_version '{expectedSchemaVersion}'."
                );
            }

            EvidenceOrigin origin = ValidateByteEnum<EvidenceOrigin>(
                ReadRequiredInt32(r, 2, "session.origin", expectedSessionId),
                "session.origin",
                expectedSessionId
            );
            AcquisitionMethod method = ValidateByteEnum<AcquisitionMethod>(
                ReadRequiredInt32(r, 3, "session.acquisition_method", expectedSessionId),
                "session.acquisition_method",
                expectedSessionId
            );
            ProvenanceVerification verification = ValidateByteEnum<ProvenanceVerification>(
                ReadRequiredInt32(r, 4, "session.provenance_verification", expectedSessionId),
                "session.provenance_verification",
                expectedSessionId
            );
            string sourceId = ReadRequiredString(r, 5, "session.source_id", expectedSessionId);
            string sourceVersion = ReadRequiredString(r, 6, "session.source_version", expectedSessionId);
            string? generatorId = r.IsDBNull(7) ? null : r.GetString(7);
            string? generatorVersion = r.IsDBNull(8) ? null : r.GetString(8);
            string? scenarioId = r.IsDBNull(9) ? null : r.GetString(9);
            string? scenarioVersion = r.IsDBNull(10) ? null : r.GetString(10);
            string? scenarioContentHash = r.IsDBNull(11) ? null : r.GetString(11);
            ulong? seed = r.IsDBNull(12)
                ? null
                : ulong.Parse(r.GetString(12), NumberStyles.None, CultureInfo.InvariantCulture);

            var provenance = new Provenance(
                origin,
                method,
                verification,
                sourceId,
                sourceVersion,
                generatorId,
                generatorVersion,
                scenarioId,
                scenarioVersion,
                scenarioContentHash,
                seed
            );

            string createdUtcText = ReadRequiredString(r, 13, "session.created_utc", expectedSessionId);
            DateTimeOffset createdUtc = DateTimeOffset.Parse(
                createdUtcText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind
            );

            RuntimeSessionState runtimeState = ValidateByteEnum<RuntimeSessionState>(
                ReadRequiredInt32(r, 14, "session.runtime_state", expectedSessionId),
                "session.runtime_state",
                expectedSessionId
            );
            OperationalOutcome? outcome = r.IsDBNull(15)
                ? null
                : ValidateByteEnum<OperationalOutcome>(
                    r.GetInt32(15),
                    "session.operational_outcome",
                    expectedSessionId
                );
            CompletenessStatus completeness = ValidateByteEnum<CompletenessStatus>(
                ReadRequiredInt32(r, 16, "session.completeness", expectedSessionId),
                "session.completeness",
                expectedSessionId
            );

            string reasonsJson = ReadRequiredString(
                r,
                17,
                "session.completeness_reasons",
                expectedSessionId
            );
            if (reasonsJson.Length > EvidenceLimits.MaxRawPayloadBytes)
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' completeness_reasons JSON exceeds maximum bounded length."
                );
            }

            string[]? parsedReasons = JsonSerializer.Deserialize<string[]>(reasonsJson);
            if (parsedReasons is null)
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' has null completeness_reasons JSON."
                );
            }

            if (
                !SessionIntegrityRules.TryValidateCompletenessReasons(
                    parsedReasons,
                    out string? reasonViolation
                )
            )
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' has invalid completeness_reasons: {reasonViolation}"
                );
            }

            if (r.IsDBNull(18))
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' has null commit_cursor."
                );
            }

            long cursor = r.GetInt64(18);
            if (cursor < 0)
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' has negative commit_cursor {cursor}."
                );
            }

            if (
                !SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                    runtimeState,
                    outcome,
                    completeness,
                    parsedReasons,
                    hasPersistedLossEvent: false,
                    out string? lifecycleViolation
                )
            )
            {
                throw new InvalidDataException(
                    $"Session '{expectedSessionId}' has contradictory lifecycle/completeness metadata: {lifecycleViolation}"
                );
            }

            return new SessionRow(
                sessionId,
                sessionSchemaVersion,
                provenance,
                createdUtc,
                runtimeState,
                outcome,
                completeness,
                [.. parsedReasons],
                cursor
            );
        }
        catch (Exception ex)
            when (ex
                    is ArgumentException
                        or FormatException
                        or OverflowException
                        or JsonException
                        or InvalidCastException
            )
        {
            throw new InvalidDataException(
                $"Corrupt or invalid session metadata for '{expectedSessionId}': {ex.Message}",
                ex
            );
        }
    }

    public static ImmutableArray<RegisteredClockSegment> ReadAndValidateClockSegments(
        SqliteConnection conn,
        SqliteTransaction tx,
        long commitCursor
    )
    {
        var segments = ImmutableArray.CreateBuilder<RegisteredClockSegment>();
        using SqliteCommand segCmd = conn.CreateCommand();
        segCmd.Transaction = tx;
        segCmd.CommandText = """
            SELECT segment_id, source_id, clock_kind, tick_frequency_hz,
                   boot_id, resolution_ticks, mapping_uncertainty_ns, started_at_append
            FROM clock_segments
            ORDER BY segment_id ASC;
            """;
        using SqliteDataReader r = segCmd.ExecuteReader();
        try
        {
            while (r.Read())
            {
                if (segments.Count >= EvidenceLimits.DefaultMaxClockSegments)
                {
                    throw new InvalidDataException(
                        "Clock segment count exceeds the supported session limit."
                    );
                }

                if (
                    r.IsDBNull(0)
                    || r.IsDBNull(1)
                    || r.IsDBNull(2)
                    || r.IsDBNull(3)
                    || r.IsDBNull(7)
                )
                {
                    throw new InvalidDataException(
                        "Clock segment row is missing required non-null columns."
                    );
                }

                var seg = new ClockSegment(
                    r.GetInt32(0),
                    r.GetString(1),
                    r.GetString(2),
                    r.GetInt64(3),
                    r.IsDBNull(4) ? null : r.GetString(4),
                    r.IsDBNull(5) ? null : r.GetInt64(5),
                    r.IsDBNull(6) ? null : r.GetInt64(6)
                );
                long startedAt = r.GetInt64(7);
                if (startedAt < 0 || startedAt > commitCursor)
                {
                    throw new InvalidDataException(
                        $"Clock segment {seg.SegmentId} has out-of-range started_at_append {startedAt} (commit_cursor={commitCursor})."
                    );
                }

                segments.Add(new RegisteredClockSegment(seg, startedAt));
            }
        }
        catch (Exception ex)
            when (ex
                    is ArgumentException
                        or FormatException
                        or OverflowException
                        or InvalidCastException
            )
        {
            throw new InvalidDataException($"Corrupt clock segment metadata: {ex.Message}", ex);
        }

        return segments.ToImmutable();
    }

    /// <summary>
    /// Validates the committed prefix [1..commit_cursor] without materializing record payloads:
    /// append contiguity, segment ownership/boundaries, storage classes, kind domain, the full
    /// kind=1/kind=2 payload-column invariants (same rules ReadRecordsAsync enforces) and quality-event
    /// loss accounting. This is a structural + per-record-invariant check. It does NOT recompute or
    /// compare a canonical digest, so it is not proof that payload bytes are untampered; use replay
    /// (<c>ReplayEngine</c>) to obtain the OVL-CANON-1 evidence digest.
    /// </summary>
    public static CommittedEvidenceSummary ValidateAndSummarizeCommittedRecords(
        SqliteConnection conn,
        SqliteTransaction tx,
        SessionRow row,
        ImmutableArray<RegisteredClockSegment> validatedSegments
    )
    {
        var segmentStartById = new Dictionary<int, long>(validatedSegments.Length);
        foreach (RegisteredClockSegment reg in validatedSegments)
        {
            if (!segmentStartById.TryAdd(reg.Segment.SegmentId, reg.StartedAtAppend))
            {
                throw new InvalidDataException(
                    $"Session '{row.SessionId}' contains duplicate clock segment {reg.Segment.SegmentId}."
                );
            }
        }

        // Query 1: Uses covering index ix_records_segment_ticks(segment_id, ticks) — which also
        // carries the INTEGER PRIMARY KEY (append_index) — to verify bounds, segment ownership,
        // registration boundaries, and storage classes without a per-row JOIN.
        long totalRowsFromIndex = 0;
        using (SqliteCommand segAggCmd = conn.CreateCommand())
        {
            segAggCmd.Transaction = tx;
            segAggCmd.CommandText = """
                SELECT
                    segment_id,
                    MIN(append_index),
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN append_index IS NULL OR typeof(append_index) != 'integer' OR append_index <= 0 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN append_index > @c THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(segment_id) != 'integer' THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(ticks) != 'integer' THEN 1 ELSE 0 END), 0)
                FROM records
                GROUP BY segment_id;
                """;
            segAggCmd.Parameters.AddWithValue("@c", row.CommitCursor);
            using SqliteDataReader sr = segAggCmd.ExecuteReader();
            while (sr.Read())
            {
                long groupCount = sr.GetInt64(2);
                long nonPositiveOrBadAppend = sr.GetInt64(3);
                long excessAppend = sr.GetInt64(4);
                long invalidSegmentType = sr.GetInt64(5);
                long invalidTicksCount = sr.GetInt64(6);

                if (nonPositiveOrBadAppend > 0)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains null, non-integer, or non-positive append_index rows."
                    );
                }

                if (excessAppend > 0)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains excess records beyond commit_cursor {row.CommitCursor}."
                    );
                }

                if (invalidSegmentType > 0 || sr.IsDBNull(0))
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains committed record(s) with invalid segment_id."
                    );
                }

                if (invalidTicksCount > 0)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains {invalidTicksCount} committed record(s) with invalid ticks."
                    );
                }

                long rawSegId = sr.GetInt64(0);
                if (rawSegId < int.MinValue || rawSegId > int.MaxValue)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains out-of-range segment_id {rawSegId}."
                    );
                }

                int segId = (int)rawSegId;
                if (!segmentStartById.TryGetValue(segId, out long startedAt))
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' contains record(s) referencing unregistered clock segment {segId}."
                    );
                }

                long minAppendIndex = sr.GetInt64(1);
                if (minAppendIndex <= startedAt)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' record {minAppendIndex} references clock segment {segId} before its registration boundary ({startedAt})."
                    );
                }

                totalRowsFromIndex = checked(totalRowsFromIndex + groupCount);
            }
        }

        if (totalRowsFromIndex != row.CommitCursor)
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' record count ({totalRowsFromIndex}) does not match commit_cursor ({row.CommitCursor})."
            );
        }

        // Query 2: single unjoined scan over [1..@c] that counts records by kind AND evaluates the
        // per-row kind=1 / kind=2 payload invariants (PayloadColumnPredicates) inside SQLite. raw_bytes is
        // only touched through typeof()/length(), so no BLOB is ever materialized in managed memory.
        long totalInRange;
        long obsCount64;
        long qualCount64;
        long evidenceCount64 = 0;
        long invalidKindCount;
        long invalidSampleCount;
        long invalidRawCount;
        using (SqliteCommand aggCmd = conn.CreateCommand())
        {
            aggCmd.Transaction = tx;
            aggCmd.CommandText = $"""
                SELECT
                    COUNT(*),
                    COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind IN (1, 2) THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 3 THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(kind) != 'integer' OR kind NOT IN (1, 2, 3, 4) THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 1 AND {PayloadColumnPredicates.InvalidSample} THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind IN (2, 4) AND {PayloadColumnPredicates.InvalidRaw} THEN 1 ELSE 0 END), 0),
                    COALESCE(SUM(CASE WHEN typeof(kind) = 'integer' AND kind = 4 THEN 1 ELSE 0 END), 0)
                FROM records
                WHERE append_index >= 1 AND append_index <= @c;
                """;
            aggCmd.Parameters.AddWithValue("@c", row.CommitCursor);
            using SqliteDataReader r = aggCmd.ExecuteReader();
            if (!r.Read())
            {
                throw new InvalidDataException(
                    $"Failed to summarize committed records for session '{row.SessionId}'."
                );
            }

            totalInRange = r.GetInt64(0);
            obsCount64 = r.GetInt64(1);
            qualCount64 = r.GetInt64(2);
            evidenceCount64 = r.GetInt64(6);
            invalidKindCount = r.GetInt64(3);
            invalidSampleCount = r.GetInt64(4);
            invalidRawCount = r.GetInt64(5);
        }

        if (totalInRange != row.CommitCursor)
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' committed record count ({totalInRange}) does not match commit_cursor ({row.CommitCursor})."
            );
        }

        if (invalidKindCount > 0)
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' contains {invalidKindCount} committed record(s) with invalid kind."
            );
        }

        if (invalidSampleCount > 0 || invalidRawCount > 0)
        {
            throw DescribeFirstInvalidPayload(conn, tx, row, invalidSampleCount, invalidRawCount);
        }

        ValidateDistinctIdentifiers(conn, tx, row);

        if (obsCount64 + qualCount64 + evidenceCount64 != row.CommitCursor)
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' record breakdown ({obsCount64} + {qualCount64} + {evidenceCount64}) does not reconcile with commit_cursor ({row.CommitCursor})."
            );
        }

        if (obsCount64 > int.MaxValue || qualCount64 > int.MaxValue)
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' record counts exceed supported Int32 inspection bounds."
            );
        }

        long knownLost = 0;
        bool hasUnknown = false;
        bool hasLossEvent = false;

        if (qualCount64 > 0)
        {
            using SqliteCommand qCmd = conn.CreateCommand();
            qCmd.Transaction = tx;
            qCmd.CommandText = """
                SELECT append_index, segment_id, ticks, channel, source_seq,
                       quality_kind, quality_stage, known_count, seq_start, seq_end
                FROM records
                WHERE append_index >= 1 AND append_index <= @c AND kind = 3
                ORDER BY append_index ASC;
                """;
            qCmd.Parameters.AddWithValue("@c", row.CommitCursor);
            using SqliteDataReader qr = qCmd.ExecuteReader();
            while (qr.Read())
            {
                long appendIndex = qr.GetInt64(0);
                try
                {
                    if (qr.IsDBNull(5) || qr.IsDBNull(6))
                    {
                        throw new InvalidDataException(
                            $"QualityEvent at append_index {appendIndex} is missing quality_kind or quality_stage."
                        );
                    }

                    int segId = qr.GetInt32(1);
                    long ticks = qr.GetInt64(2);
                    string? channel = qr.IsDBNull(3) ? null : qr.GetString(3);
                    long? sourceSeq = qr.IsDBNull(4) ? null : qr.GetInt64(4);
                    QualityKind qKind = ValidateByteEnum<QualityKind>(
                        qr.GetInt32(5),
                        "records.quality_kind",
                        row.SessionId
                    );
                    string stage = qr.GetString(6);
                    long? knownCount = qr.IsDBNull(7) ? null : qr.GetInt64(7);
                    long? seqStart = qr.IsDBNull(8) ? null : qr.GetInt64(8);
                    long? seqEnd = qr.IsDBNull(9) ? null : qr.GetInt64(9);

                    var qualityEvent = new QualityEvent(
                        new ClockTimestamp(segId, ticks),
                        qKind,
                        stage,
                        knownCount,
                        channel,
                        sourceSeq,
                        seqStart,
                        seqEnd
                    );
                    SessionIntegrityRules.AccumulateQualityLoss(
                        qualityEvent,
                        ref knownLost,
                        ref hasUnknown,
                        ref hasLossEvent
                    );
                }
                catch (Exception ex)
                    when (ex
                            is ArgumentException
                                or FormatException
                                or OverflowException
                                or InvalidCastException
                    )
                {
                    throw new InvalidDataException(
                        $"Invalid QualityEvent at append_index {appendIndex}: {ex.Message}",
                        ex
                    );
                }
            }
        }

        if (
            row.CompletenessReasons.Contains("UnknownTail", StringComparer.Ordinal)
            || row.CompletenessReasons.Contains("UnknownSourceLoss", StringComparer.Ordinal)
        )
        {
            hasUnknown = true;
        }

        if (
            !SessionIntegrityRules.TryValidateLifecycleAndCompleteness(
                row.RuntimeState,
                row.OperationalOutcome,
                row.Completeness,
                row.CompletenessReasons,
                hasLossEvent,
                out string? finalViolation
            )
        )
        {
            throw new InvalidDataException(
                $"Session '{row.SessionId}' completeness invariant violated: {finalViolation}"
            );
        }

        return new CommittedEvidenceSummary(
            (int)obsCount64,
            (int)qualCount64,
            validatedSegments.Length,
            knownLost,
            hasUnknown,
            hasLossEvent
        );
    }

    // Error path only: locate the first offending row so the message is actionable.
    private static InvalidDataException DescribeFirstInvalidPayload(
        SqliteConnection conn,
        SqliteTransaction tx,
        SessionRow row,
        long invalidSampleCount,
        long invalidRawCount
    )
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT append_index, kind FROM records
            WHERE append_index >= 1 AND append_index <= @c
              AND ((kind = 1 AND {PayloadColumnPredicates.InvalidSample})
                OR (kind IN (2, 4) AND {PayloadColumnPredicates.InvalidRaw}))
            ORDER BY append_index ASC LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@c", row.CommitCursor);
        using SqliteDataReader r = cmd.ExecuteReader();
        string where = r.Read()
            ? $" First at append_index {r.GetInt64(0)} (kind {r.GetInt64(1)})."
            : string.Empty;
        return new InvalidDataException(
            $"Session '{row.SessionId}' contains {invalidSampleCount} invalid SyntheticSample and {invalidRawCount} invalid RawBytes committed record payload(s).{where}"
        );
    }

    /// <summary>
    /// Validates the identifier-typed payload columns (signal_id, unit, format_id) of the committed prefix
    /// once per DISTINCT value, through the Core constructors ReadRecordsAsync itself uses, so the
    /// charset / length / whitespace rules have exactly one definition. (Per-row SQL GLOB was measured at
    /// roughly 3x the cost of this approach; a managed per-row scan was measured slower too.)
    /// Storage classes were already enforced per row by <see cref="PayloadColumnPredicates"/>.
    /// </summary>
    private static void ValidateDistinctIdentifiers(
        SqliteConnection conn,
        SqliteTransaction tx,
        SessionRow row
    )
    {
        using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT DISTINCT signal_id, unit FROM records WHERE append_index >= 1 AND append_index <= @c AND kind = 1;";
            cmd.Parameters.AddWithValue("@c", row.CommitCursor);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                string signal = r.GetString(0);
                string? unit = r.IsDBNull(1) ? null : r.GetString(1);
                try
                {
                    _ = new SampleMeasurement(signal, CapabilityAvailability.Supported, SampleValidity.Missing, unit, null);
                }
                catch (ArgumentException)
                {
                    // The untrusted value is deliberately not echoed.
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' has an invalid signal_id or unit identifier in a SyntheticSample record. Identifiers must be 1..{EvidenceLimits.MaxIdentifierBytes} bytes of [A-Za-z0-9._:/-]."
                    );
                }
            }
        }

        using (SqliteCommand cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT DISTINCT format_id FROM records WHERE append_index >= 1 AND append_index <= @c AND kind = 2;";
            cmd.Parameters.AddWithValue("@c", row.CommitCursor);
            using SqliteDataReader r = cmd.ExecuteReader();
            while (r.Read())
            {
                try
                {
                    _ = OwnedBytes.CopyFrom(r.GetString(0), ReadOnlySpan<byte>.Empty);
                }
                catch (ArgumentException)
                {
                    throw new InvalidDataException(
                        $"Session '{row.SessionId}' has an invalid format_id identifier in a RawBytes record. Identifiers must be 1..{EvidenceLimits.MaxIdentifierBytes} bytes of [A-Za-z0-9._:/-]."
                    );
                }
            }
        }
    }

    /// <summary>
    /// Per-row SQL predicates for the non-identifier invariants ReadRecordsAsync enforces through
    /// SampleMeasurement / FixedPointValue / OwnedBytes: storage classes, enum domains, the value
    /// truth table (Valid requires a value, non-Valid forbids one, Unsupported/NotApplicable cannot be
    /// Valid), paired mantissa/scale_exponent, exponent range, and raw payload length (via length(),
    /// so the BLOB is never read into managed memory).
    /// NULL SAFETY: no COALESCE (it forces boolean materialization; measured ~2.4x slower). Instead every
    /// column is guarded by a typeof() test BEFORE any comparison on it, so a NULL / wrong-type value
    /// short-circuits the OR chain to TRUE (invalid) and a comparison can never evaluate to NULL for a
    /// row that reaches it. Reordering terms can break this; SqliteInspectionParityTests pins every case.
    /// </summary>
    internal static class PayloadColumnPredicates
    {
        public static readonly string InvalidSample = $"""
            (typeof(signal_id) != 'text'
                OR typeof(availability) != 'integer' OR availability NOT BETWEEN 1 AND 4
                OR typeof(validity) != 'integer' OR validity NOT BETWEEN 1 AND 5
                OR (unit IS NOT NULL AND typeof(unit) != 'text')
                OR (mantissa IS NULL) != (scale_exponent IS NULL)
                OR (mantissa IS NOT NULL AND (typeof(mantissa) != 'integer' OR typeof(scale_exponent) != 'integer'
                    OR scale_exponent NOT BETWEEN {EvidenceLimits.MinScaleExponent} AND {EvidenceLimits.MaxScaleExponent}))
                OR (validity = 1) != (mantissa IS NOT NULL)
                OR (validity = 1 AND availability IN (2, 4)))
            """;

        public static readonly string InvalidRaw = $"""
            (typeof(format_id) != 'text'
                OR typeof(raw_bytes) != 'blob' OR length(raw_bytes) > {EvidenceLimits.MaxRawPayloadBytes})
            """;
    }

    private static string ReadRequiredMetadata(
        SqliteConnection conn,
        SqliteTransaction tx,
        string key
    )
    {
        using SqliteCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT value FROM metadata WHERE key = @k;";
        cmd.Parameters.AddWithValue("@k", key);
        object? raw = cmd.ExecuteScalar();
        if (raw is null or DBNull)
        {
            throw new InvalidDataException($"Missing required metadata key '{key}'.");
        }

        return Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static string ReadRequiredString(
        SqliteDataReader reader,
        int ordinal,
        string columnName,
        string sessionId
    )
    {
        if (reader.IsDBNull(ordinal))
        {
            throw new InvalidDataException(
                $"Session '{sessionId}' has null required column '{columnName}'."
            );
        }

        return reader.GetString(ordinal);
    }

    private static int ReadRequiredInt32(
        SqliteDataReader reader,
        int ordinal,
        string columnName,
        string sessionId
    )
    {
        if (reader.IsDBNull(ordinal))
        {
            throw new InvalidDataException(
                $"Session '{sessionId}' has null required column '{columnName}'."
            );
        }

        return reader.GetInt32(ordinal);
    }

    private static TEnum ValidateByteEnum<TEnum>(int value, string columnName, string sessionId)
        where TEnum : struct, Enum
    {
        if (value is < 0 or > 255)
        {
            throw new InvalidDataException(
                $"Invalid {columnName} enum value {value} in session '{sessionId}'."
            );
        }

        TEnum parsed = (TEnum)(object)(byte)value;
        if (!Enum.IsDefined(parsed))
        {
            throw new InvalidDataException(
                $"Undefined {typeof(TEnum).Name} value {value} in '{columnName}' for session '{sessionId}'."
            );
        }

        return parsed;
    }
}
