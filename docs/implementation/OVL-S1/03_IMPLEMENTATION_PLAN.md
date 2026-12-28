# OVL-S1 — Implementation Plan

- **Task ID:** `OVL-S1`
- **Branch:** `fix/OVL-S1-strict-inspection-integrity`

---

## Ordered Engineering Steps

### Step 1 — Create Task Branch & Measure Baseline Performance
1. **What:** Create `fix/OVL-S1-strict-inspection-integrity` from `main` (`418c8d2`) and add `tests/OpenVehicleLab.Storage.Tests/InspectionThroughputBenchmarkTests.cs` + `Testing/BenchmarkQualitySource.cs`.
2. **Why:** Isolate work cleanly and capture unmodified `InspectAsync` P50/P95/P99 latency and allocations before changing production code.
3. **Existing files:** `tests/OpenVehicleLab.Storage.Tests/RecorderThroughputBenchmarkTests.cs` (pattern reference).
4. **New files:** `InspectionThroughputBenchmarkTests.cs`, `Testing/BenchmarkQualitySource.cs`.
5. **Interfaces affected:** None.
6. **Expected behaviour:** Explicit benchmark runs against 15, 450, 5k (no quality), 5k (quality), and 25k workloads.
7. **Failure modes:** MSBuild multi-proc worker failure in sandbox (mitigated via `--disable-build-servers -m:1`).
8. **Required tests:** Baseline benchmark execution.
9. **Completion criteria:** Branch checked out, baseline metrics recorded. *(Completed.)*
10. **Dependencies:** None.

### Step 2 — Author Pre-Implementation Docs
1. **What:** Write `00_TASK_OVERVIEW.md`, `01_ENGINEERING_SPECIFICATION.md`, `02_TECHNICAL_DESIGN.md`, `03_IMPLEMENTATION_PLAN.md` under `docs/implementation/OVL-S1/`.
2. **Why:** Lock down requirements, invariants, alternatives, and acceptance criteria before editing `src/`.
3. **Existing files:** None.
4. **New files:** `docs/implementation/OVL-S1/00..03`.
5. **Interfaces affected:** None.
6. **Expected behaviour:** Complete traceable specification aligned with `EVIDENCE.md` and `CANONICAL.md`.
7. **Failure modes:** Contradicting existing Core/Storage contracts (prevented by reading all callers before drafting).
8. **Required tests:** Review against `docs/contracts/`.
9. **Completion criteria:** All 4 pre-implementation docs written before any `src/` edit.
10. **Dependencies:** Step 1.

### Step 3 — Implement Pure Domain Rules in `OpenVehicleLab.Core`
1. **What:** Add `src/OpenVehicleLab.Core/Recording/SessionIntegrityRules.cs` and delegate duplicate validation/loss accumulation in `CanonicalEvidenceStreamHasher.cs` and `ReplayEngine.cs`.
2. **Why:** Eliminate duplicated completeness/loss rules across `Core` and `Storage.Sqlite` without adding external dependencies to `Core`.
3. **Existing files:** `CanonicalEvidenceStreamHasher.cs`, `ReplayEngine.cs`.
4. **New files:** `src/OpenVehicleLab.Core/Recording/SessionIntegrityRules.cs`.
5. **Interfaces affected:** Adds `public static class SessionIntegrityRules` in `OpenVehicleLab.Core.Recording`. Existing public signatures remain unchanged.
6. **Expected behaviour:** Identical exception types (`ArgumentException`, `ArgumentOutOfRangeException`, `InvalidOperationException`) preserved in existing callers.
7. **Failure modes:** Changing exception types expected by existing `Core.Tests` or `Storage.Tests`.
8. **Required tests:** `SessionIntegrityRulesTests.cs` + full `Core.Tests` (incl. `CoreDependencyGuardTests`).
9. **Completion criteria:** Clean Release build (0 warnings) and all `Core.Tests` (except known sandbox `pwsh` warning test) pass.
10. **Dependencies:** Step 2.

### Step 4 — Implement Shared SQLite Integrity Validator
1. **What:** Add `CommittedEvidenceSummary.cs`, `ValidatedMetadataVersions.cs`, and `SqliteSessionIntegrityValidator.cs` in `src/OpenVehicleLab.Storage.Sqlite/`.
2. **Why:** Centralize strict read-only metadata, `session`, `clock_segments`, `[1..commit_cursor]` records, `QualityEvent`, and completeness validation.
3. **Existing files:** `SqliteSchema.cs`, `SessionRow.cs`.
4. **New files:** `CommittedEvidenceSummary.cs`, `ValidatedMetadataVersions.cs`, `SqliteSessionIntegrityValidator.cs`.
5. **Interfaces affected:** Internal types only (`internal` visibility).
6. **Expected behaviour:** Rejects all corrupt/contradictory/unsupported databases with `InvalidDataException` without modifying DB/WAL files.
7. **Failure modes:** Uncaught `ArgumentException`/`JsonException`/`FormatException`/`OverflowException`/`InvalidCastException` escaping instead of `InvalidDataException`; `NULL` column crashes.
8. **Required tests:** Tested through `InspectionIntegrityAndParityTests.cs`.
9. **Completion criteria:** Compiles cleanly with 0 analyzer warnings.
10. **Dependencies:** Step 3.

### Step 5 — Wire `SqliteSessionStore`, `SqliteCommittedEvidenceReader`, and `DedicatedSqliteSessionWriter`
1. **What:** Replace duplicated/incomplete validation in `InspectAsync`, `RecoverAsync` (Phase 1 + Phase 2), `OpenTerminalSnapshot`, and `ValidateFinalization` with calls to `SqliteSessionIntegrityValidator` and `SessionIntegrityRules`.
2. **Why:** Enforce strict parity across inspect, recovery preflight, and replay/export.
3. **Existing files:** `SqliteSessionStore.cs`, `SqliteCommittedEvidenceReader.cs`, `DedicatedSqliteSessionWriter.cs`.
4. **New files:** None.
5. **Interfaces affected:** Public method signatures unchanged; missing `session` row now throws `InvalidDataException` consistently; corrupt/contradictory terminal sessions throw `InvalidDataException` upfront in `OpenTerminalSnapshot` (CLI exit `6`) while valid non-terminal sessions continue throwing `InvalidOperationException` (CLI exit `7`).
6. **Expected behaviour:** All existing storage and CLI tests pass; `F-S1` and `F-S2` reproductions fail safely.
7. **Failure modes:** Breaking valid live-session inspection or valid `RecoverAsync` workflows.
8. **Required tests:** Full `Storage.Tests` suite + `InspectionIntegrityAndParityTests.cs`.
9. **Completion criteria:** Clean build and passing regression + new parity/corruption tests.
10. **Dependencies:** Step 4.

### Step 6 — Independent Oracle, Parity/Corruption Tests, Concurrency & Benchmarks
1. **What:** Add `IndependentStorageIntegrityOracle.cs`, `InspectionIntegrityAndParityTests.cs`, and re-run `InspectionThroughputBenchmarkTests`.
2. **Why:** Provide independent verification against 25+ corruption/contradiction modes, live WAL concurrency, CLI exit codes, and post-change performance metrics.
3. **Existing files:** `InspectionThroughputBenchmarkTests.cs`.
4. **New files:** `IndependentStorageIntegrityOracle.cs`, `InspectionIntegrityAndParityTests.cs`.
5. **Interfaces affected:** None.
6. **Expected behaviour:** Oracle and production code agree 100% across all valid and invalid test cases; byte-for-byte immutability preserved; post-change benchmark within 2× baseline.
7. **Failure modes:** Performance regression or flaky concurrency timing (avoided via `ManualResetEventSlim`/barrier synchronization).
8. **Required tests:** All 4 test assemblies + explicit benchmark.
9. **Completion criteria:** Zero unexpected test failures; benchmark results captured.
10. **Dependencies:** Step 5.

### Step 7 — Independent Review, Documentation & Git Handover
1. **What:** Conduct line-by-line review of `git diff main`, complete `04`–`11` docs under `docs/implementation/OVL-S1/`, update `ROADMAP.md`, `CAPABILITY_CATALOGUE.md`, `RISK_REGISTER.md`, commit cleanly on task branch, and run final post-commit verification.
2. **Why:** Ensure evidence accuracy, code quality, and reproducible handover.
3. **Existing files:** `docs/ROADMAP.md`, `docs/product/CAPABILITY_CATALOGUE.md`, `docs/agents/RISK_REGISTER.md`.
4. **New files:** `docs/implementation/OVL-S1/04..11`.
5. **Completion criteria:** Clean working tree (only untracked `docs/audit/` untouched), final build/test run after last commit, and handover report complete.
6. **Dependencies:** Step 6.
