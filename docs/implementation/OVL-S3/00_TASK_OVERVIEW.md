# OVL-S3 — Task Overview: Cross-Process Serialization & Bounded Atomic Hardening for Local JSON Stores

- **Task ID:** `OVL-S3`
- **Branch:** `fix/ovl-s3-concurrent-context-storage`
- **Base Commit:** `ea73ebda2619c42f1eabd5a881637a70e71206fd`
- **Priority:** `P1` (Concurrency & data-loss defect — remediates audit finding `F-S3`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) accepted; physical gates `G1`–`G5` remain **Unpassed**. Offline synthetic software only.

---

## 1. Problem Context

Audit finding `F-S3` (`docs/audit/05_EVIDENCE_STORAGE_AND_REPLAY.md`) identified a classic read-modify-write lost-update race and unbounded read risk across OpenVehicleLab's three standalone JSON sidecar stores:
- `LocalVehicleHistoryStore` (`src/OpenVehicleLab.Core/Diagnostics/LocalVehicleHistoryStore.cs`)
- `LocalGuidedInvestigationStore` (`src/OpenVehicleLab.Core/Diagnostics/LocalGuidedInvestigationStore.cs`)
- `LocalResearchNoteStore` (`src/OpenVehicleLab.Desktop/LocalResearchNoteStore.cs`)

Previously, all three stores read entire JSON files into memory without size bounds, mutated in-memory lists without cross-process locking, and replaced target files via a fixed `<targetPath>.tmp` staging path. Concurrent mutations across threads or processes (e.g., two Desktop instances or Desktop + CLI) could silently drop distinct-key updates, stall or collide on guided-investigation revision increments, collide on the shared `.tmp` staging file, or read arbitrarily large/malformed files without structured error classification.

---

## 2. Scope & Boundaries

### In Scope
1. Introduce dependency-free `OpenVehicleLab.Core.Diagnostics` contracts (one primary type per file):
   - `LocalContextStorageErrorKind`
   - `LocalContextStorageException`
   - `LocalJsonStoreOptions`
   - `AtomicLockedJsonFile`
2. Refactor `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, and `LocalResearchNoteStore` to execute bounded reads and atomic read-modify-write updates inside a cross-process exclusive `.lock` file (`<targetPath>.lock`).
3. Preserve all existing public method signatures, retention caps (`500` / `200` / `500`), and backward compatibility with existing valid JSON files, while adding optional `LocalJsonStoreOptions` constructor parameters and `CancellationToken` overloads.
4. Add deterministic thread/barrier, real child-process, killed-lock-holder, fault-injection, permission, oversized-stream, malformed-JSON, semantic-validation, and `[Explicit]` benchmark tests.

### Explicit Exclusions
- No SQLite migration of JSON sidecars.
- No edits to `MainWindow.xaml.cs`, `AcquisitionMonitor*`, `OpenVehicleLab.Core.csproj`, `OpenVehicleLab.slnx`, or `docs/audit/`.
- No external dependencies added to `OpenVehicleLab.Core` (`CoreDependencyGuardTests` remains 7/7 passing).
- No physical hardware access or serial port operations (`G1`–`G5` remain unrun).
