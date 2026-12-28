# OVL-S1 — Task Overview: Strict Inspection Integrity & Shared Persisted-Session Validation

- **Task ID:** `OVL-S1`
- **Branch:** `fix/OVL-S1-strict-inspection-integrity`
- **Base Commit:** `418c8d2` (`main`)
- **Priority:** `P0` (Data integrity / fundamental correctness — remediates audit finding `F-S1`, plus shared preflight seam for `F-S2`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) accepted; physical gates `G1`–`G5` unpassed. Offline synthetic software only.

---

## 1. Repository State at Task Start

1. **Branch & Commit:** Started on `main` at `418c8d26daae77d9b82585fd71ab46951234c3db` (`feat(diagnostics): add software-only ELM/STN acquisition and Monitor integration`), branched cleanly to `fix/OVL-S1-strict-inspection-integrity`.
2. **Uncommitted User Files:** `docs/audit/` (`05_EVIDENCE_STORAGE_AND_REPLAY.md`, `06_DESKTOP_AND_USER_EXPERIENCE.md`) exist as untracked files and are preserved untouched outside Git staging.
3. **Solution Structure:** 6 `src/` projects (`Core`, `Protocol`, `Adapters.Wire`, `Storage.Sqlite`, `Cli`, `Desktop`) and 4 `tests/` projects (`Core.Tests`, `Protocol.Tests`, `Adapters.Wire.Tests`, `Storage.Tests`) plus `tests/DesktopReplaySmoke.cs`.
4. **Baseline Build & Test Results (`.NET 10.0.405` SDK, `.NET 10.0.16` runtime, Windows 10.0.26300 X64, `--disable-build-servers -m:1`):**
   - Solution Release build: **0 Warnings, 0 Errors**.
   - `OpenVehicleLab.Adapters.Wire.Tests`: 57 passed, 0 failed, 0 skipped.
   - `OpenVehicleLab.Protocol.Tests`: 19 passed, 0 failed, 0 skipped.
   - `OpenVehicleLab.Storage.Tests`: 89 passed, 0 failed, 3 explicit skipped (`RecorderThroughputBenchmarkTests`).
   - `OpenVehicleLab.Core.Tests`: 116 passed, 1 failed (`TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr`, caused by sandbox `pwsh -NoProfile` profile access denial emitting a warning to `stderr` outside test control; `CoreDependencyGuardTests` and all domain/diagnostic tests passed).

---

## 2. Candidate Task Evaluation & Selection Rationale

Candidate engineering items identified from `docs/audit/` (`F-S1`, `F-S2`, `F-S3`, `F-D1`–`F-D5`) and `docs/ROADMAP.md`:

| Candidate | Priority | Rationale & Dependencies | Selected? |
|---|---|---|---|
| **OVL-S1 (`F-S1` + `F-S2` preflight)** | **P0** | `SqliteSessionStore.InspectAsync` trusts persisted `completeness` without reconciling `commit_cursor`, `records` contiguity, `canonical_version`, `clock_segments`, `QualityEvent` invariants, or lifecycle contradictions. `ovl inspect --require-complete` exits `0` on damaged databases that `ovl replay` rejects. Shared preflight fix also protects `RecoverAsync` (`F-S2`). | **Yes** |
| `OVL-S3` (`F-S3`) | P1 | Whole-file JSON read-modify-write race in `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, `LocalResearchNoteStore`. Does not corrupt SQLite raw evidence. | Deferred to next task |
| `OVL-D1`–`OVL-D5` (`F-D1`–`F-D5`) | P1 | Desktop WPF UI state/lifetime/identity issues (`AcquisitionMonitor`, `MainWindow`, `LocalResearchNoteStore`). Lower priority than P0 SQLite evidence-integrity contradiction. | Deferred |
| Product v0.2 `diff` / HTML report | P2/P3 | New features should not be built over an inspection path that can falsely certify damaged evidence as `Complete`. | Deferred |
| Physical Gates `G1`–`G5` | Gated | Hardware unverified; explicitly prohibited without owner checkpoint. | Prohibited |

---

## 3. Objectives & Boundaries

### In Scope
1. Extract pure, UI/storage-free session lifecycle and completeness invariants into `OpenVehicleLab.Core.Recording.SessionIntegrityRules` and reuse them from `CanonicalEvidenceStreamHasher` and `ReplayEngine`.
2. Introduce a shared read-only SQLite validator (`OpenVehicleLab.Storage.Sqlite.SqliteSessionIntegrityValidator`) validating metadata versions (`schema_version` + `canonical_version`), `session` row fields/enums/JSON/lifecycle consistency, `clock_segments`, committed `[1..commit_cursor]` record contiguity and bounds, `RecordKind` validity, segment boundary invariants, `QualityEvent` payload validity, and completeness-vs-loss consistency.
3. Route `SqliteSessionStore.InspectAsync`, `SqliteSessionStore.RecoverAsync` (Phase 1 read-only preflight), and `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` through the shared validator, and align `DedicatedSqliteSessionWriter.ValidateFinalization` with `SessionIntegrityRules`.
4. Add unit tests, an independent raw-SQLite verification oracle, a comprehensive F-S1/F-S2 corruption & contradiction parity suite (including CLI `ovl inspect` / `ovl replay` exit-code verification), concurrency/cancellation tests, and before/after latency/allocation benchmarks.

### Explicit Exclusions
- No changes to `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, or `LocalResearchNoteStore` (`F-S3`).
- No changes to `OpenVehicleLab.Desktop` (`F-D1`–`F-D5`).
- No changes to public signatures of `SessionInspectionSnapshot`, `EvidenceSnapshotHeader`, `ISessionInspector`, or `ISessionRecovery`.
- No physical hardware access, serial port opening, or modifications to `docs/audit/` or `TestProcessRunnerTests.cs`.
