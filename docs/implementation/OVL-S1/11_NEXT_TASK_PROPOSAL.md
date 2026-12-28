# OVL-S1 — Next Authorized Task Proposal

- **Recommended Next Task:** `OVL-S3` — **Cross-Process Serialization & Bounded Read Hardening for Local JSON Sidecar Stores**
- **Priority:** `P1` (Reliability & critical data-loss defect — remediates audit finding `F-S3`)
- **Hardware Dependency:** None (offline Windows/cross-platform software only; Gate `G0` scope)

---

## 1. Selection Rationale

With `F-S1` (stale inspection completeness) and the `F-S2` recovery preflight gap resolved in `OVL-S1`, the remaining storage reliability finding from `docs/audit/05_EVIDENCE_STORAGE_AND_REPLAY.md` is **`F-S3`**:
- `LocalVehicleHistoryStore` (`src/OpenVehicleLab.Core/Diagnostics/LocalVehicleHistoryStore.cs`)
- `LocalGuidedInvestigationStore` (`src/OpenVehicleLab.Core/Diagnostics/LocalGuidedInvestigationStore.cs`)
- `LocalResearchNoteStore` (`src/OpenVehicleLab.Desktop/LocalResearchNoteStore.cs`)

All three stores currently load an entire JSON file without file-size bounds, mutate an in-memory collection, and replace the target file without an exclusive cross-process mutex/lock (`FileStream` / OS lock) and, in `LocalResearchNoteStore`, via a fixed temporary file path. Concurrent mutations (e.g., two Desktop instances or CLI + Desktop) can silently overwrite each other's edits (lost updates) or fail on temp-path collisions, and oversized/malformed sidecars are read unboundedly into memory.

Selecting `OVL-S3` ahead of `OVL-D1`–`OVL-D5` (`OpenVehicleLab.Desktop` UI lifecycle fixes) keeps the storage/persistence layer completely sound before hardening the WPF UI layer (`F-D5` directly calls `LocalResearchNoteStore`!).

---

## 2. Scope, Dependencies, Complexity & Risks

- **Dependencies:** None (orthogonal to `OVL-S1`; directly unblocks clean error/concurrency handling in `OVL-D5`).
- **Estimated Complexity:** Small–Medium.
- **Key Deliverables:**
  1. Shared bounded JSON read/update utility (enforcing max file size before `ReadAllText`/deserialization, unique temp staging path, atomic move/replace, and explicit cross-process lock file / `FileShare.None` lock with bounded wait/timeout).
  2. Refactor `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, and `LocalResearchNoteStore` to execute atomic read-modify-write inside the exclusive lock without swallowing I/O or JSON errors.
  3. Multi-process / multi-task concurrent mutation tests (verifying zero lost updates when two writers upsert distinct keys concurrently), oversized-file rejection tests, malformed-JSON preservation tests, and unique staging cleanup tests.
- **Risks:** Windows `File.Replace` / `File.Move(overwrite: true)` sharing violations if external readers open the file concurrently without `FileShare.ReadWrite`; mitigate with explicit lock-file coordination and bounded retry on transient read sharing violations only.

---

## 3. Proposed Implementation Prompt for `OVL-S3`

```text
Implement OVL-S3 (remediating audit finding F-S3) on a dedicated branch from the accepted OVL-S1 baseline:

1. Inspect `LocalVehicleHistoryStore.cs`, `LocalGuidedInvestigationStore.cs`, and `LocalResearchNoteStore.cs` plus all callers in `OpenVehicleLab.Desktop` and tests.
2. Design a minimal, dependency-free cross-process lock + bounded atomic JSON read-modify-write mechanism (preserving `Core` dependency boundaries and `CODE_STYLE.md` one-type-per-file rules):
   - Acquire an exclusive sidecar lock file before reading and holding through temp-file staging and atomic replace.
   - Enforce an explicit maximum file byte limit before reading/deserializing untrusted local JSON files.
   - Use unique temporary staging filenames (`Guid`) cleaned up on failure.
   - Never silently swallow corrupt JSON or write failures; surface clear, typed exceptions.
3. Add deterministic tests covering:
   - Concurrent multi-task and multi-process distinct-key upserts/deletes (proving zero lost updates).
   - Oversized JSON sidecar rejection before full deserialization.
   - Malformed JSON rejection without corrupting or deleting existing user files.
   - Temp-file cleanup on simulated failure.
4. Keep physical safety gates untouched, preserve `docs/audit/`, run full Release build and test verification, and document evidence under `docs/implementation/OVL-S3/`.
```
