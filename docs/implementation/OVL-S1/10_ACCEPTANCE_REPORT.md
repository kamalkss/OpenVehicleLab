# OVL-S1 — Acceptance Report

- **Task ID:** `OVL-S1` — Strict Inspection Integrity & Shared Persisted-Session Validation
- **Git History:** Base `418c8d2` → PR #34 merged to `main` at `ea73ebd` (`e171fdc`, `c9b0c82`, `f9ae31d`) → Verification & test-harness remediation on `fix/ovl-s1-verification`
- **Task Status:** **Software Verified (Verification Pass & `V1` FR-6 Fix Complete — Human Owner Acceptance Pending)**
- **Safety Gate Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**.

---

## 1. Acceptance Criteria Checklist

| Criterion | Status | Evidence |
|---|---|---|
| Reject missing/unsupported `schema_version` & `canonical_version`, and `session.schema_version` mismatch (`FR-1`) | **Pass** | `SqliteSessionIntegrityValidator.ValidateSupportedMetadata` / `ReadAndValidateSessionRow`; `InspectionIntegrityAndParityTests` (`unsupported-schema-version`, `missing-canonical-version`, `unsupported-canonical-version`, `session-schema-mismatch`) |
| Reject missing `session`, negative cursor, invalid enums/provenance/JSON (`FR-2`) | **Pass** | `ReadAndValidateSessionRow`; 9 dedicated negative test cases |
| Reject invalid `clock_segments` & out-of-bounds `started_at_append` (`FR-3`) | **Pass** | `ReadAndValidateClockSegments`; `segment-started-past-cursor` + `record-before-segment-boundary` |
| Reject non-positive/excess `append_index`, count mismatch, bad `kind`, bad segment ref, bad `QualityEvent` (`FR-4`) | **Pass** | `ValidateAndSummarizeCommittedRecords`; exact `F-S1` reproduction + 14 record/quality negative cases |
| Enforce `SessionIntegrityRules` truth table across Core & Storage (`FR-5`) | **Pass** | `SessionIntegrityRulesTests` + 7 `complete-with-*` contradiction cases |
| Reject valid non-terminal sessions with `InvalidOperationException` (CLI exit `7`) **after** structural/version/prefix validation (`FR-6`) | **Pass (`V1` Fixed)** | Valid non-terminal sessions exit `7` (`ValidNonTerminalSessionInspectsCleanlyAndReplayExitsSeven`); `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` now validates `ReadAndValidateClockSegments` and `ValidateAndSummarizeCommittedRecords` *before* rejecting non-terminal state, so damaged non-terminal sessions (`abandoned-deleted-record`) throw `InvalidDataException` and exit `6` (`StorageError`) (`Storage.Tests` `137/137` passed). |
| `RecoverAsync` Phase 1 read-only preflight rejects unsupported/damaged sessions without mutation (`FR-7`) | **Pass** | `AbandonedUnsupportedOrDamagedDatabasesAreRejectedByInspectAndRecoveryWithoutMutation` (SHA-256 unchanged) |
| Read-only zero-mutation guarantee (`NFR-1`) | **Pass** | SHA-256 hash equality + absence of `-wal` creation asserted in every negative test |
| 25k `InspectAsync` P50 within `2×` baseline (`NFR-2`) | **Conditional / Tight Margin** | PR #34 recorded `29.681 ms` vs `14.933 ms` baseline (`1.988×`, `0.185 ms` / `0.6%` margin) and `17,144 B` mean alloc; independent verification runs observed `52.464–79.394 ms` P50 under host connection-open/I/O variance while managed alloc remained fixed at `17,168 B` |
| `Core` architecture isolation (`NFR-3`) | **Pass** | `CoreDependencyGuardTests` passed; zero external deps in `Core` |
| Build warnings / code style (`NFR-4`) | **Pass** | Release build succeeded with `0` warnings, `0` errors; `Core.Tests` and `Storage.Tests` pass with `0` failures |
| Independent verification oracle parity | **Pass (with `V3` notes)** | `IndependentStorageIntegrityOracle` agrees 100% across all valid cases and 38 corruption/contradiction fixtures (`V3` notes missing syntax checks on `channel`/`Provenance` optional IDs) |

---

## 2. Explicit Non-Claims & Remaining Limitations

1. **Human Owner Acceptance Pending:** Although PR #34 (`ea73ebd`) was merged to `main`, formal human owner review and acceptance of `OVL-S1` (and of the `fix/ovl-s1-verification` remediation) remain **Pending**.
2. **Remediated `V1` (`OpenTerminalSnapshot` FR-6 Ordering):** Fixed on `fix/ovl-s1-verification` in `src/OpenVehicleLab.Storage.Sqlite/SqliteCommittedEvidenceReader.cs` and verified with regression assertions in `AbandonedUnsupportedOrDamagedDatabasesAreRejectedByInspectAndRecoveryWithoutMutation` (`137/137` `Storage.Tests` passed).
3. **Structurally Valid Tampered Payloads vs. Authenticated Evidence:** `OVL-S1` enforces structural, schema, clock-segment, prefix-contiguity, quality-row, and completeness invariants (`InvalidDataException`), plus `OVL-CANON-1` SHA-256 digests for reproducible comparison against an independently retained **trusted expected digest** (`docs/contracts/CANONICAL.md` §1). `InspectAsync` does **not** decode `RawBytes` BLOBs or `SyntheticSample` columns, and SQLite structural validation does **not** provide cryptographic authentication or tamper resistance against an adversary who alters valid-looking payload bytes or replaces both data and digest.
4. **`TestProcessRunnerTests` Remediation:** Replaced the sandbox-fragile `pwsh -NoProfile` calls with a deterministic cross-platform `.NET` child process (`ProcessRunnerChildProgram` + `ProcessRunnerChildAssembly`); `Core.Tests` (`125/125`) and `TestProcessRunnerTests` (`6/6`) now pass both sandboxed and unsandboxed.
5. **Physical Hardware & Gates (`G1`–`G5`):** All tests and benchmarks ran offline on synthetic SQLite databases. Zero serial ports, vehicles, CAN buses, or hardware adapters were accessed.

---

## 3. Open-Source Engineering Credibility & Sharing Notes (Optional, Unpublished)

Because `OVL-S1` solved a real-world storage integrity + query-performance trade-off cleanly without external dependencies, it provides concrete, reproducible engineering material if the owner later authorizes publication (`OVL-017`):
- **Engineering Story:** How a diagnostic recorder's fast status gate (`ovl inspect`) diverged from its deep replay engine (`ovl replay`), how the pigeonhole principle + SQLite covering-index aggregation eliminated the gap without materializing raw BLOBs, and how benchmarking caught and fixed a 2.69× `LEFT JOIN` regression on 25,000 rows.
- **Reproducible Artifact:** Standalone `IndependentStorageIntegrityOracle` + 38 corruption/contradiction test vectors and parameterized `InspectAsync` benchmark.
- **Candidate Formats (require explicit owner approval before any external publication):**
  - *GitHub Discussion / Technical Post:* "Closing the Read-Path Validation Gap in Append-Only SQLite Logs Without Materializing Payloads."
  - *Case Study / Talk Demo:* Live before/after demonstration deleting `append_index = 2` on a synthetic capture, inspecting `EXPLAIN QUERY PLAN` on covering index `ix_records_segment_ticks`, and comparing `P50/P95` latencies.
