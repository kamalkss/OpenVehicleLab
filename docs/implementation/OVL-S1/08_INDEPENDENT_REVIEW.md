# OVL-S1 — Independent Review Report

- **Task ID:** `OVL-S1`
- **Merged Commit Audited:** `ea73ebda2619c42f1eabd5a881637a70e71206fd` (PR #34: `e171fdc`, `c9b0c82`, `f9ae31d` from base `418c8d2`)
- **Verification Branch:** `fix/ovl-s1-verification`
- **Review Scope:** Post-merge audit of `ea73ebd` against `01_ENGINEERING_SPECIFICATION.md`, exception boundaries, cancellation/disposal, `IndependentStorageIntegrityOracle.cs`, all 38 corruption/contradiction fixtures, `TestProcessRunnerTests.cs`, and `InspectionThroughputBenchmarkTests.cs`. Note: software verification does not substitute for human owner acceptance, which remains **Pending**.

---

## 1. PR #34 Pre-Merge Review Findings (Historical — Resolved in `e171fdc`)

### Finding R1 (Major — Performance): `OR typeof(append_index)` Full Scan & Per-Row `LEFT JOIN` Regressed 25k Latency by 2.69×
- **Location:** `src/OpenVehicleLab.Storage.Sqlite/SqliteSessionIntegrityValidator.cs`.
- **Resolution:** Replaced the 3 `EXISTS` queries + `LEFT JOIN` with a covering-index `GROUP BY segment_id` scan over `ix_records_segment_ticks(segment_id, ticks)` plus an unjoined `[1..commit_cursor]` aggregate scan.

### Finding R2 (Minor — Exception Boundary): Duplicate `segment_id` on Altered Table Could Leak `ArgumentException`
- **Location:** `src/OpenVehicleLab.Storage.Sqlite/SqliteSessionIntegrityValidator.cs`, `ValidateAndSummarizeCommittedRecords` / `ReadAndValidateSessionRow`.
- **Resolution:** Switched to `segmentStartById.TryAdd(...)` throwing `InvalidDataException`, and added an explicit `StringComparison.Ordinal` check on `session.id`.

### Finding R3 (Minor — Code Style): Two Primary Types in `IndependentStorageIntegrityOracle.cs`
- **Location:** `tests/OpenVehicleLab.Storage.Tests/Testing/IndependentStorageIntegrityOracle.cs`.
- **Resolution:** Extracted `OracleIntegrityReport` into `tests/OpenVehicleLab.Storage.Tests/Testing/OracleIntegrityReport.cs`.

### Finding R4 (Minor — Test Assumption): `quality-and-absence` Scenario Completeness Expectation
- **Location:** `tests/OpenVehicleLab.Storage.Tests/InspectionIntegrityAndParityTests.cs`.
- **Resolution:** Corrected `[TestCase(ScenarioCatalog.QualityAndAbsenceId, true)]` (`Unsupported` signals do not imply recorder loss).

---

## 2. Independent Post-Merge Audit Findings (`ea73ebd` on `fix/ovl-s1-verification`)

### Finding V1 (Major — Spec FR-6 Mismatch / Production Defect, Fixed on `fix/ovl-s1-verification`): `OpenTerminalSnapshot` Checked Terminal State Before Segment & Record Integrity
- **Location:** `src/OpenVehicleLab.Storage.Sqlite/SqliteCommittedEvidenceReader.cs`, `OpenTerminalSnapshot` (lines 95–119).
- **Evidence:**
  - `01_ENGINEERING_SPECIFICATION.md` FR-6 requires: *"`OpenTerminalSnapshotAsync` MUST reject valid non-terminal sessions (`RuntimeState` not `Finalized`/`Faulted`, or `OperationalOutcome == null`) with `InvalidOperationException` AFTER structural/version/prefix validation passes."* `09_ENGINEERING_LEARNING_GUIDE.md` §5 likewise expects corrupt non-terminal sessions to throw `InvalidDataException` (`ovl replay` exit `6` `StorageError`).
  - However, `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` checks `row.RuntimeState is not (RuntimeSessionState.Finalized or RuntimeSessionState.Faulted) || !row.OperationalOutcome.HasValue` at lines 96–105 and throws `InvalidOperationException` **before** calling `ReadAndValidateClockSegments` (lines 107–112) and `ValidateAndSummarizeCommittedRecords` (lines 113–118).
  - Consequently, on a non-terminal (`Recording`) database whose `records` or `clock_segments` are corrupted (e.g., `abandoned-deleted-record` in `InspectionIntegrityAndParityTests.cs`: `DELETE FROM records WHERE append_index = 2;` leaving `commit_cursor = 3` and 2 rows):
    - `InspectAsync` throws `InvalidDataException` (`ovl inspect` exits `6`).
    - `RecoverAsync` returns `SessionRecoveryStatus.CorruptOrUnsupported`.
    - `IndependentStorageIntegrityOracle.Verify` returns `IsValid = false`.
    - **`OpenTerminalSnapshotAsync` throws `InvalidOperationException` (`ovl replay` exits `7` `NonTerminalSession` instead of `6` `StorageError`).**
  - Existing tests missed this because `AbandonedCorruptionCases` (`InspectionIntegrityAndParityTests.cs` lines 300–319) verifies `InspectAsync`, `RecoverAsync`, `IndependentStorageIntegrityOracle`, and `ovl inspect`, but omits `OpenTerminalSnapshotAsync` / `ovl replay`.
- **Status:** **Resolved on `fix/ovl-s1-verification`** — moved the non-terminal `InvalidOperationException` guard directly below `ReadAndValidateClockSegments` and `ValidateAndSummarizeCommittedRecords`, and added `OpenTerminalSnapshotAsync` (`InvalidDataException`) + CLI `ovl replay` (exit `6`) assertions to `AbandonedUnsupportedOrDamagedDatabasesAreRejectedByInspectAndRecoveryWithoutMutation`. Re-verified via `OpenVehicleLab.Storage.Tests` (`137/137` passing, `0` failures).

### Finding V2 (Minor — Test Portability & Sandbox Reliability, Fixed): `TestProcessRunnerTests` Relied on `pwsh` User Profile Access
- **Location:** `tests/OpenVehicleLab.Core.Tests/Testing/TestProcessRunnerTests.cs`.
- **Evidence:** On baseline `ea73ebd`, `TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr` passed unsandboxed (`6/6`) but failed inside restricted Windows sandboxes (`5/6` passed, `1` failed) because `pwsh -NoProfile` attempted to read `OneDrive\Documents\PowerShell\powershell.config.json`, received access denied, and wrote a 271-character `WARNING:` to `stderr`. All 4 `pwsh` invocations (`NormalExitCapturesBothStdoutAndStderr`, `ConcurrentStdoutAndStderrDoesNotDeadlockAndBoundsOutput`, `NonTerminatingProcessTriggersTimeoutAndCleansUpChild`, `ArgumentBoundariesAndSpacesRemainIntact`) carried this external shell dependency.
- **Resolution:** Replaced all 4 `pwsh` invocations with a deterministic cross-platform `.NET` child host (`ProcessRunnerChildProgram.cs` + `ProcessRunnerChildAssembly.cs` using BCL `PersistedAssemblyBuilder` + `dotnet exec`) without weakening any `StdOut`/`StdErr`/timeout/argument assertions or modifying `src/` or `OpenVehicleLab.slnx`. Verified `6/6` pass both sandboxed and unsandboxed.

### Finding V3 (Minor — Independent Oracle Blind Spots): `IndependentStorageIntegrityOracle.cs` Omits Identifier Syntax & Checked Arithmetic
- **Location:** `tests/OpenVehicleLab.Storage.Tests/Testing/IndependentStorageIntegrityOracle.cs` (lines 77–80, 189–197, 268–292).
- **Evidence:**
  - `SqliteSessionIntegrityValidator` constructs `Provenance` and `QualityEvent` domain objects, enforcing `[A-Za-z0-9._:/-]`, `1..128` UTF-8 bytes on `source_id`, `source_version`, `generator_id`, `generator_version`, `scenario_id`, `scenario_version`, `quality_stage`, and `channel`, plus the `65,536`-char `completeness_reasons` JSON guard and `clock_segments` optional field invariants.
  - `IndependentStorageIntegrityOracle` checks only `string.IsNullOrWhiteSpace` on `source_id`, `source_version`, `clock_segments.source_id`/`clock_kind`, and `quality_stage`; it skips `channel` and optional `Provenance` identifier syntax checks and uses unchecked subtraction `sEnd.Value - sStart.Value + 1` at line 289 (vs `checked(...)` in `QualityEvent.cs`).
  - None of the 38 existing fixtures in `InspectionIntegrityAndParityTests.cs` hit those gaps, so parity holds across all 38 tested vectors, though the oracle is slightly weaker than production on malformed identifier strings.

### Finding V4 (Minor — Performance Headroom & I/O Variance): 25k `InspectAsync` Margin Is Razor-Thin (`1.988×`)
- **Location:** `docs/implementation/OVL-S1/07_PERFORMANCE_REPORT.md` & `InspectionThroughputBenchmarkTests.cs`.
- **Evidence:** PR #34's `29.681 ms` P50 vs `14.933 ms` baseline (`1.988×`) sat `0.185 ms` (`0.6%`) under the `2×` ceiling; independent re-runs under variable host load observed `52.464 ms` and `79.394 ms` P50 (`87.331 ms` and `199.682 ms` P95) due to unpooled connection-open / OS I/O jitter while managed allocations stayed fixed at `17,168 B`.

### Finding V5 (Minor — Documentation Reconciliation): Stale Branch Status & Superseded `LEFT JOIN` SQL in Docs
- **Location:** `docs/implementation/OVL-S1/02_TECHNICAL_DESIGN.md` §5, `05`, `07`, `08`, `10`.
- **Evidence:** PR #34 (`ea73ebd`) was already merged to `main`, yet `05`/`08`/`10` still described `fix/OVL-S1-strict-inspection-integrity` as unmerged and `02_TECHNICAL_DESIGN.md` §5 still displays the superseded `LEFT JOIN` SQL rather than the final covering-index `GROUP BY` query. Reconciled in `05`, `07`, `08`, and `10` on `fix/ovl-s1-verification` while preserving human owner acceptance as **Pending**.

---

## 3. Audit Checklist Summary

| Audit Dimension | Status | Notes |
|---|---|---|
| `SqliteSessionIntegrityValidator.cs` exception boundaries | **Pass** | Translates `ArgumentException`, `FormatException`, `OverflowException`, `JsonException`, `InvalidCastException`, and `SqliteException` into `InvalidDataException`; `TryAdd` guards duplicate `segment_id`. Relies on `INTEGER PRIMARY KEY` uniqueness for `append_index`. |
| Cancellation & disposal (`InspectAsync`, `RecoverAsync`, `OpenTerminalSnapshot`) | **Pass** | Pre-cancelled token throws `OperationCanceledException`; all connections, transactions, commands, readers, and `SessionLock` are deterministically disposed on error paths (`Microsoft.Data.Sqlite` queries execute synchronously once opened). |
| `SessionIntegrityRules` vs `Faulted` + null outcome | **Pass (Note)** | `SessionIntegrityRules` permits `Faulted` with `operationalOutcome == null`, whereas `OpenTerminalSnapshot` rejects `null` outcome as `InvalidOperationException` (exit `7`); `DedicatedSqliteSessionWriter` never writes `Faulted` with `null` outcome. |
| `OpenTerminalSnapshot` FR-6 ordering | **Pass (`V1` Fixed)** | Segment/record integrity runs before the non-terminal `InvalidOperationException` check; verified across all 4 `AbandonedCorruptionCases` (`exit 6`) and `ValidNonTerminalSessionInspectsCleanlyAndReplayExitsSeven` (`exit 7`). |
| Tampered valid payloads vs authenticated evidence | **Pass (Documented)** | `CANONICAL.md` §1, `06_FAILURE_MODE_ANALYSIS.md` §2, and `10_ACCEPTANCE_REPORT.md` §2 explicitly distinguish structural/envelope integrity + trusted-digest comparison from adversarial tamper resistance. |
| Architecture boundaries (`CoreDependencyGuardTests`) | **Pass** | `OpenVehicleLab.Core` retains zero external references (`125/125` `Core.Tests` green). |
| `CODE_STYLE.md` & analyzer rules | **Pass** | `TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`, `0` warnings, `0` errors; new test helpers follow one primary type per file. |
| Historical audit files (`docs/audit/05*`, `06*`) | **Pass** | Verified untouched. |
