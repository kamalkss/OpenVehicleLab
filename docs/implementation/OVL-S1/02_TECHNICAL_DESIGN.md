# OVL-S1 — Technical Design

- **Task ID:** `OVL-S1`
- **Target Assemblies:** `OpenVehicleLab.Core`, `OpenVehicleLab.Storage.Sqlite`

---

## 1. Design Alternatives Considered

| Criterion | Option A: Full Streaming Replay Inside `InspectAsync` | Option B: Ad-hoc SQL Checks in `InspectAsync` & `RecoverAsync` | Option C (Selected): Pure `Core` Rules + Shared SQLite Integrity Validator |
|---|---|---|---|
| **Correctness & Parity** | High — reuses `OpenTerminalSnapshot` + `CanonicalEvidenceStreamHasher`, but cannot inspect active non-terminal sessions without changing terminal semantics | Low — duplicates rules across `InspectAsync`, `RecoverAsync`, `OpenTerminalSnapshot`, and `CanonicalEvidenceStreamHasher`, risking drift | High — single source of truth in `Core.Recording.SessionIntegrityRules` + `SqliteSessionIntegrityValidator` shared across all 3 SQLite entry points |
| **Performance (25k+ rows)** | Poor — reads and allocates every `RAW_BYTES` BLOB and hashes every record on every `InspectAsync` poll | Fast, if kept aggregate-based | Fast — `O(log N)` PK boundary seeks + 1 aggregate SQL query over `[1..commit_cursor]` + conditional scan of `kind = 3` quality rows only |
| **Live-Session Support** | Breaks active-session inspection unless terminal checks are weakened | Works, if written carefully | Works cleanly — separates structural/prefix integrity (`InvalidDataException`) from terminal-state check (`InvalidOperationException` in `OpenTerminalSnapshot` only) |
| **Maintainability** | Medium | Poor — duplicated logic across 4 files | High — one pure rule module in `Core`, one SQLite validator class in `Storage.Sqlite` |
| **Architecture Boundaries** | Preserves `Core` | Preserves `Core` | Preserves `Core` (zero external deps; `CoreDependencyGuardTests` intact) |

**Decision:** Select **Option C**. It guarantees structural, version, segment, quality-row, and lifecycle/completeness parity between `InspectAsync`, `RecoverAsync` preflight, and `OpenTerminalSnapshotAsync` while keeping `InspectAsync` `O(N)` inside SQLite C native aggregation (avoiding managed BLOB allocations for `RawBytes` and `SyntheticSample` rows).

---

## 2. Component Architecture

```mermaid
flowchart TB
    subgraph Core["OpenVehicleLab.Core (zero external deps)"]
        SIR["SessionIntegrityRules\n(lifecycle, completeness, reasons, loss accumulation)"]
        CESH["CanonicalEvidenceStreamHasher"]
        RE["ReplayEngine"]
        CESH --> SIR
        RE --> SIR
    end

    subgraph Storage["OpenVehicleLab.Storage.Sqlite"]
        VAL["SqliteSessionIntegrityValidator\n(metadata, session row, clock_segments,\nprefix [1..c], quality rows)"]
        STORE["SqliteSessionStore\n(InspectAsync, RecoverAsync)"]
        READER["SqliteCommittedEvidenceReader\n(OpenTerminalSnapshot)"]
        WRITER["DedicatedSqliteSessionWriter\n(ValidateFinalization, AppendBatchCore)"]
        STORE --> VAL
        READER --> VAL
        VAL --> SIR
        WRITER --> SIR
    end

    subgraph Hosts["Application Hosts"]
        CLI["OpenVehicleLab.Cli\n(InspectCommand, ReplayCommand)"]
        DESK["OpenVehicleLab.Desktop\n(DesktopSessionService)"]
        CLI --> STORE
        DESK --> STORE
    end
```

---

## 3. Read-Snapshot Transaction & Validation Sequence

```mermaid
sequenceDiagram
    participant Caller as Caller (Inspect / Recover / Reader)
    participant Store as SqliteSessionStore / Reader
    participant Val as SqliteSessionIntegrityValidator
    participant Rules as SessionIntegrityRules (Core)
    participant DB as SQLite (Mode=ReadOnly, DEFERRED tx)

    Caller->>Store: InspectAsync / OpenTerminalSnapshot / RecoverAsync(Phase 1)
    Store->>DB: Open Mode=ReadOnly + BeginTransaction()
    Note over DB: Snapshot pinned at first read (WAL safe)
    Store->>Val: ValidateSupportedMetadata(conn, tx)
    Val->>DB: SELECT schema_version, canonical_version FROM metadata
    Store->>Val: ReadAndValidateSessionRow(conn, tx, id, schemaVersion)
    Val->>Rules: TryValidateCompletenessReasons & TryValidateLifecycleAndCompleteness(header)
    alt Terminal Snapshot Only
        Store->>Store: Check RuntimeState in {Finalized, Faulted} && Outcome != null
        Note right of Store: If non-terminal -> InvalidOperationException (CLI Exit 7)
    end
    Store->>Val: ReadAndValidateClockSegments(conn, tx, commitCursor)
    Val->>DB: SELECT * FROM clock_segments ORDER BY segment_id
    Store->>Val: ValidateAndSummarizeCommittedRecords(conn, tx, row, segCount)
    Val->>DB: EXISTS(append_index <= 0) & EXISTS(append_index > @c)
    Val->>DB: Aggregate COUNT/SUM join records..clock_segments for [1..@c]
    opt QualityEventCount > 0
        Val->>DB: SELECT kind=3 rows in [1..@c] ORDER BY append_index
        Val->>Rules: AccumulateQualityLoss(QualityEvent, ...)
    end
    Val->>Rules: TryValidateLifecycleAndCompleteness(..., hasLossEvent)
    alt Any integrity or consistency violation
        Val-->>Caller: InvalidDataException (RecoverAsync -> CorruptOrUnsupported, 0 bytes mutated)
    else Valid
        Val-->>Caller: SessionRow + Segments + CommittedEvidenceSummary
    end
```

---

## 4. Failure & Exception Mapping

- **Storage / Integrity Violation (`InvalidDataException`):** Missing/unsupported `schema_version` or `canonical_version`, schema mismatch between `metadata` and `session`, missing `session` row, negative `commit_cursor`, non-positive or >`commit_cursor` `append_index`, count mismatch in `[1..commit_cursor]`, undefined enum, malformed `completeness_reasons` JSON, unregistered/out-of-bounds `clock_segments`, invalid `QualityEvent` fields, contradictory `Complete` state/outcome/reasons/loss.
  - `InspectCommand`: catches `InvalidDataException` → exit code `6` (`StorageError`).
  - `ReplayCommand`: catches `InvalidDataException` → exit code `6` (`StorageError`).
  - `RecoverAsync`: catches `InvalidDataException` in Phase 1 → returns `SessionRecoveryStatus.CorruptOrUnsupported` with zero writes.
- **Valid Non-Terminal Session (`InvalidOperationException`):** Thrown **only** by `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` when structural validation passes and `RuntimeState` is `Created`/`Recording`/`Draining` (or `Faulted` with `OperationalOutcome == null`).
  - `ReplayCommand`: catches `InvalidOperationException` → exit code `7` (`NonTerminalSession`).
  - `InspectAsync`: succeeds and returns the live snapshot (`RuntimeState = Recording`, `Completeness = Incomplete`).

---

## 5. SQL Query Design & Complexity

1. **Boundary checks (`O(log N)` PK B-tree seeks):**
   - `SELECT EXISTS(SELECT 1 FROM records WHERE append_index <= 0);`
   - `SELECT EXISTS(SELECT 1 FROM records WHERE append_index > @c);`
2. **Single-pass aggregate (`O(N)` inside native SQLite C engine, zero managed row allocations):**
   ```sql
   SELECT
       COUNT(*),
       COALESCE(SUM(CASE WHEN r.kind IN (1, 2) THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN r.kind = 3 THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN r.kind NOT IN (1, 2, 3) THEN 1 ELSE 0 END), 0),
       COALESCE(SUM(CASE WHEN cs.segment_id IS NULL
                           OR cs.started_at_append < 0
                           OR cs.started_at_append > @c
                           OR r.append_index <= cs.started_at_append
                         THEN 1 ELSE 0 END), 0)
   FROM records r
   LEFT JOIN clock_segments cs ON cs.segment_id = r.segment_id
   WHERE r.append_index >= 1 AND r.append_index <= @c;
   ```
   - Note: `COALESCE(SUM(...), 0)` safely handles empty tables (`commit_cursor = 0`).
   - Because `r.kind` and `r.segment_id` are `NOT NULL` in `SqliteSchema`, `CASE WHEN r.kind NOT IN (1, 2, 3)` would catch any non-1/2/3 integer, and if a mutated schema made `r.kind` nullable, `r.kind IS NULL OR r.kind NOT IN (1, 2, 3)` catches `NULL` too! We include `r.kind IS NULL OR` for defense-in-depth.
3. **Conditional quality-row scan (`O(Q)` where `Q = QualityEventCount`, skipped completely when `Q == 0`):**
   - Validates `quality_kind`, `quality_stage`, `known_count`, `seq_start`, `seq_end` via `QualityEvent` constructor and accumulates loss via `SessionIntegrityRules.AccumulateQualityLoss`.
