# OVL-S1 — Engineering Specification: Strict Inspection Integrity & Shared Persisted-Session Validation

- **Task ID:** `OVL-S1`
- **Status:** Specification approved for implementation on `fix/OVL-S1-strict-inspection-integrity`
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [CANONICAL.md](../../contracts/CANONICAL.md) · [SAFETY.md](../../SAFETY.md)

---

## 1. Problem Statement

`SqliteSessionStore.InspectAsync` is OpenVehicleLab's read-only status gate for durable SQLite sessions (`ovl inspect`, `ovl inspect --require-complete`, `RecordingCoordinator` ambiguous-commit reconciliation, and `DesktopSessionService.OpenSessionReadOnlyAsync`). Currently, `InspectAsync` trusts the persisted `session.completeness` column and performs only superficial checks (`schema_version == "1.0"`, `SELECT COUNT(*)`, and a naive scan of `kind = 3`). It fails to reconcile `commit_cursor` against actual rows in `records`, ignores `metadata.canonical_version`, ignores `session.schema_version` parity, ignores invalid `RecordKind` values or orphaned/out-of-bounds `clock_segments`, and accepts contradictory states such as `Completeness = Complete` combined with a `KnownGap` quality event or `OperationalOutcome != StoppedNormally`.

Simultaneously, `SqliteSessionStore.RecoverAsync` uses the same incomplete preflight (`VerifySupportedSchema` + `ReadSessionRow`), allowing recovery to open `ReadWrite` and mutate sessions carrying an unsupported `canonical_version` or mismatched `session.schema_version`.

---

## 2. Current Behaviour vs. Desired Behaviour

### Observed Current Behaviour (Verified in Source)
- `src/OpenVehicleLab.Storage.Sqlite/SqliteSessionStore.cs`:
  - `InspectAsync` (lines 113–204) calls `VerifySupportedSchema` (checking only `metadata.schema_version == '1.0'`), reads `SessionRow`, executes `COUNT(*)` for `kind IN (1, 2)` and `kind = 3` at `append_index <= @c`, scans `kind = 3` for `KnownGap`/`UnknownGap`/`QueueOverflow`, and returns `SessionInspectionSnapshot` with `row.Completeness` verbatim.
  - `ReadSessionRow` (lines 487–550) throws `InvalidOperationException` if the `session` row is missing, leaves enum casts unchecked, calls `JsonSerializer.Deserialize<string[]>(...) ?? []` (treating JSON `"null"` as `[]`), and does not validate `session.schema_version == metadata.schema_version` or `commit_cursor >= 0`.
  - `RecoverAsync` (lines 308–315) runs `VerifySupportedSchema` + `ReadSessionRow` in Phase 1, omitting `canonical_version`, `session.schema_version`, and record integrity checks before transitioning to Phase 2 (`ReadWrite`).
- `src/OpenVehicleLab.Storage.Sqlite/SqliteCommittedEvidenceReader.cs`:
  - `OpenTerminalSnapshot` (lines 86–194) checks `schema_version`, `canonical_version`, `session.schema_version`, `actualCommittedCount == row.CommitCursor`, and `clock_segments` (`started_at_append <= @c`). However, it does not check `append_index <= 0` or `append_index > commit_cursor` during header validation, nor does it check contradictory `Complete` vs loss events/state/outcome upfront; those contradictions only fail later inside `CanonicalEvidenceStreamHasher` with `InvalidOperationException` (causing `ovl replay` to report exit code `7` `NonTerminalSession` instead of `6` `StorageError`).
- `src/OpenVehicleLab.Cli/Commands/InspectCommand.cs`:
  - Exits `0` (`Success`) whenever `InspectAsync` returns without throwing and `--require-complete` passes `snapshot.Completeness == CompletenessStatus.Complete`.

### Desired Behaviour
1. `InspectAsync` MUST validate the persisted session's metadata versions, session header, clock segments, committed record prefix `[1..commit_cursor]`, quality rows, and lifecycle/completeness invariants inside a single read-only SQLite transaction before returning a `SessionInspectionSnapshot`.
2. Any damaged, truncated, out-of-bounds, version-mismatched, malformed, or internally contradictory persisted session MUST fail `InspectAsync` with `InvalidDataException` (and therefore fail `ovl inspect` and `ovl inspect --require-complete` with exit code `6` `StorageError`) without mutating a single byte on disk.
3. Valid non-terminal active sessions (`Created`, `Recording`, `Draining` in WAL mode) MUST still be inspectable by `InspectAsync` without error, provided their persisted prefix `[1..commit_cursor]` and invariants are consistent.
4. `RecoverAsync` Phase 1 read-only preflight MUST execute the same validation before opening `ReadWrite`, returning `SessionRecoveryStatus.CorruptOrUnsupported` with zero bytes mutated when unsupported or damaged.
5. `OpenTerminalSnapshotAsync` MUST share the same upfront validation so `InspectAsync` and `OpenTerminalSnapshotAsync` never disagree on the validity of a terminal session, and corrupt/contradictory terminal sessions fail with `InvalidDataException` (CLI `ovl replay` exit code `6` `StorageError`), reserving `InvalidOperationException` (exit code `7` `NonTerminalSession`) strictly for valid non-terminal sessions.

---

## 3. Evidence & Why This Matters

- **Audit Evidence (`F-S1`, `docs/audit/05_EVIDENCE_STORAGE_AND_REPLAY.md`):** Deleting `append_index = 2` from a disposable copy of a complete `obd-diagnostic-demo` session (reducing 15 rows to 14 while leaving `commit_cursor = 15` and `completeness = Complete`) caused `ovl inspect --require-complete` to exit `0` (`Complete`, `Observations: 14`, `Commit cursor: 15`), while `ovl replay --digest --decoder v2` exited `6` on the count mismatch.
- **Long-Term Vision Contribution:** OpenVehicleLab's core value proposition is *"a vehicle diagnostic flight recorder that records honestly, replays reproducibly and allows evidence to be reinterpreted without destroying original observations."* If the read-only inspection gate (`ovl inspect --require-complete`, `DesktopSessionService`, and `RecordingCoordinator` reconciliation) can certify damaged or contradictory captures as `Complete`, downstream engineers, automated scripts, and future AI/MCP consumers would trust corrupted evidence.

---

## 4. Relevant Engineering Fundamentals

1. **SQLite WAL Snapshot Isolation:** Opening a `Mode=ReadOnly` connection and starting a `DEFERRED` transaction (`conn.BeginTransaction()`) locks a consistent MVCC snapshot across multiple `SELECT` statements (`metadata`, `session`, `clock_segments`, `records`) as of the first read, even while a writer concurrently appends batches in WAL mode.
2. **Contiguous Prefix Invariant (`[1..commit_cursor]`):** Because `append_index` is an `INTEGER PRIMARY KEY` (`CHECK (append_index > 0)`), row uniqueness is enforced by the B-tree key. Proving contiguity of `[1..commit_cursor]` reduces mathematically to:
   - `NOT EXISTS (SELECT 1 FROM records WHERE append_index <= 0)` (handles tables altered/created without the `CHECK` constraint),
   - `NOT EXISTS (SELECT 1 FROM records WHERE append_index > @c)` (rejects uncommitted/orphan tail rows beyond `commit_cursor` that would otherwise be silently ignored), and
   - `COUNT(*) WHERE append_index >= 1 AND append_index <= @c == @c` (pigeonhole principle over distinct positive integers `[1..c]`).
3. **Discriminated-Union & Single-Source Invariants:** Pure domain rules (`SessionIntegrityRules` in `Core`) ensure `CanonicalEvidenceStreamHasher`, `DedicatedSqliteSessionWriter`, `SqliteSessionStore`, and `SqliteCommittedEvidenceReader` enforce one authoritative state/completeness truth table without duplicating rules or leaking storage types into `Core`.
4. **Exception Taxonomy at CLI Boundaries:** `InspectCommand`, `ReplayCommand`, and `ExportCommand` map `InvalidDataException` → `ExitCodes.StorageError` (`6`), `InvalidOperationException` → `ExitCodes.NonTerminalSession` (`7` in `ReplayCommand`), and `ArgumentException` → `ExitCodes.InvalidUsage` (`2`). Persisted corruption MUST consistently translate to `InvalidDataException` so malformed JSON/enums/timestamps inside SQLite never misreport as CLI usage errors (`2`) or unhandled exceptions (`10`).

---

## 5. Requirements

### Functional Requirements
- **FR-1:** `InspectAsync` and `OpenTerminalSnapshotAsync` MUST reject missing or unsupported `metadata.schema_version` (`!= "1.0"`) and `metadata.canonical_version` (`!= "OVL-CANON-1"`), as well as `session.schema_version != metadata.schema_version`, with `InvalidDataException`.
- **FR-2:** `InspectAsync`, `OpenTerminalSnapshotAsync`, and `RecoverAsync` preflight MUST reject missing `session` rows, negative `commit_cursor`, undefined enum values (`EvidenceOrigin`, `AcquisitionMethod`, `ProvenanceVerification`, `RuntimeSessionState`, `OperationalOutcome`, `CompletenessStatus`), invalid `created_utc` / `seed_u64` / `Provenance` fields, and malformed or rule-violating `completeness_reasons` JSON (`"null"`, non-array, invalid identifiers, duplicates, >64 entries).
- **FR-3:** `InspectAsync`, `OpenTerminalSnapshotAsync`, and `RecoverAsync` preflight MUST validate all `clock_segments` rows (`ClockSegment` domain invariants, count ≤ `1024`, `0 <= started_at_append <= commit_cursor`).
- **FR-4:** `InspectAsync`, `OpenTerminalSnapshotAsync`, and `RecoverAsync` preflight MUST verify that:
  - No `records` row has `append_index <= 0` or `append_index > commit_cursor`.
  - Total rows in `records` within `[1..commit_cursor]` equals `commit_cursor`.
  - Every committed record has `kind IN (1, 2, 3)`.
  - Every committed record references a valid `clock_segments.segment_id` with `append_index > started_at_append`.
  - Every committed `QualityEvent` (`kind = 3`) satisfies `QualityEvent` constructor invariants (`quality_kind`, `quality_stage`, `known_count` rules for `KnownGap` vs `UnknownGap`, `seq_end >= seq_start`).
- **FR-5:** `SessionIntegrityRules.TryValidateLifecycleAndCompleteness` MUST reject contradictory header/loss combinations (`Complete` with `RuntimeState != Finalized`, `OperationalOutcome != StoppedNormally`, non-empty `completeness_reasons`, or any persisted loss quality event `KnownGap`/`UnknownGap`/`QueueOverflow`; `Finalized` with `OperationalOutcome == null`; non-terminal states `Created`/`Recording`/`Draining` with non-null `OperationalOutcome` or `Completeness == Complete`; `Faulted` with `Completeness == Complete`).
- **FR-6:** `OpenTerminalSnapshotAsync` MUST reject valid non-terminal sessions (`RuntimeState` not `Finalized`/`Faulted`, or `OperationalOutcome == null`) with `InvalidOperationException` AFTER structural/version/prefix validation passes.
- **FR-7:** `RecoverAsync` Phase 1 MUST perform all FR-1..FR-5 validations strictly in `Mode=ReadOnly` before opening `Mode=ReadWrite`, returning `SessionRecoveryStatus.CorruptOrUnsupported` with zero bytes modified on failure.

### Non-Functional Requirements
- **NFR-1 (Read-Only Guarantee):** `InspectAsync` and `RecoverAsync` Phase 1 MUST open SQLite with `Mode = SqliteOpenMode.ReadOnly` and never create/modify DB or WAL bytes.
- **NFR-2 (Performance):** On a 25,000-record session without quality events, `InspectAsync` P50 latency MUST stay within 2× of the measured baseline (`14.933 ms` P50 / `15,280 B` mean allocation) without loading all `SyntheticSample`/`RawBytes` payloads into managed memory.
- **NFR-3 (Architecture Boundary):** `OpenVehicleLab.Core` MUST retain zero references to SQLite, UI, or serial/USB assemblies (`CoreDependencyGuardTests` green).
- **NFR-4 (Code Style):** Strict adherence to `Directory.Build.props` (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`) and `docs/engineering/CODE_STYLE.md` (one primary type per file, XML docs on public APIs).

---

## 6. Concrete Examples & State Transitions

| Scenario | Persisted State / Mutation | `InspectAsync` | `OpenTerminalSnapshotAsync` | `RecoverAsync` | `ovl inspect --require-complete` |
|---|---|---|---|---|---|
| Valid complete session | `Finalized`, `StoppedNormally`, `Complete`, `cursor=15`, 15 valid records | Returns `Complete` | Opens snapshot | `AlreadyFinalized` (no write) | Exit `0` |
| Deleted middle record (`F-S1`) | `Complete`, `cursor=15`, 14 rows (`append_index=2` deleted) | Throws `InvalidDataException` | Throws `InvalidDataException` | `CorruptOrUnsupported` (no write) | Exit `6` |
| Stale `Complete` + `KnownGap` | `Finalized`, `StoppedNormally`, `Complete`, 1 `KnownGap` in `[1..c]` | Throws `InvalidDataException` | Throws `InvalidDataException` | `CorruptOrUnsupported` (no write) | Exit `6` |
| Unsupported `canonical_version` (`F-S2`) | `Recording`, `canonical_version='OVL-CANON-99'` | Throws `InvalidDataException` | Throws `InvalidDataException` | `CorruptOrUnsupported` (no write) | Exit `6` |
| Valid active recording | `Recording`, `outcome=NULL`, `Incomplete`, `cursor=5`, 5 valid rows | Returns `Recording`/`Incomplete` | Throws `InvalidOperationException` | `ActiveWriterDetected` (locked) or `RecoveredAsCrashed` (abandoned) | Exit `5` |
| Valid empty terminal session | `Finalized`, `StoppedNormally`, `Complete`, `cursor=0`, 0 rows | Returns `Complete`, `cursor=0` | Opens empty snapshot | `AlreadyFinalized` | Exit `0` |

---

## 7. Acceptance Criteria & Verification Strategy

1. **Domain Unit Tests:** `SessionIntegrityRulesTests` verifies every branch of `IsLossQualityKind`, `AccumulateQualityLoss`, `TryValidateCompletenessReasons`, and `TryValidateLifecycleAndCompleteness`.
2. **Independent Oracle Parity:** `IndependentStorageIntegrityOracle` (independent raw `Microsoft.Data.Sqlite` queries) agrees 100% with `InspectAsync` and `OpenTerminalSnapshotAsync` across valid scenarios and 25+ corruption/contradiction fixtures.
3. **Byte-Immutability:** Before/after SHA-256 hashes of `.sqlite` files confirm zero mutation on all rejected `InspectAsync` and `RecoverAsync` calls.
4. **CLI Exit Codes:** Process-level tests confirm `ovl inspect` and `ovl inspect --require-complete` exit `6` on damaged/contradictory sessions, and `ovl replay --digest` exits `6` on corrupt terminal sessions and `7` on valid non-terminal sessions.
5. **Concurrency & Benchmarks:** Live WAL writer + concurrent `InspectAsync` polling never triggers false corruption errors; post-change benchmark verifies latency/allocation parity against baseline.
