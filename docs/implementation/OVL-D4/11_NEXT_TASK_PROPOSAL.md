# OVL-D4 — Next Authorized Task Proposal

- **Recommended Next Task:** `OVL-D5` (Wave 2C) — **Recoverable Local Context Storage Error Boundaries in `MainWindow`**
- **Priority:** `P1` (Desktop shell resilience — remediates audit finding `F-D5`)
- **Hardware Dependency:** None (offline WPF software only; Gate `G0` scope)

---

## 1. Rationale

With `OVL-D4` (`F-A1` + `F-D4`) complete and integrated alongside `OVL-D3`, `MainWindow` now has deterministic window-owned acquisition lifecycle management and unambiguous workspace-qualified session identity, comparison invalidation, and recurrence batching.

However, `MainWindow.xaml.cs` still calls `_noteStore.SaveNote` / `DeleteNote`, `_guidedStore.Save` / `FindMatch`, and `_historyStore.LoadForVehicle` / `Upsert` / `Delete` directly without catching `LocalContextStorageException` (`LockTimeout`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `PermissionDenied`, `Cancelled`, `IoFailure`) introduced in `OVL-S3` (audit finding `F-D5`).

## 2. Proposed Scope (`OVL-D5`, Wave 2C)

1. Wrap all `_noteStore`, `_guidedStore`, and `_historyStore` read/write paths in `MainWindow.xaml.cs` with clean `LocalContextStorageException` boundaries that surface actionable error feedback (`ShowError` / status bar) while preserving user-entered form edits and keeping any active simulator recording or loaded diagnostic session undisrupted.
2. Add deterministic STA WPF tests for malformed, oversized, read-only, and lock-timed-out sidecar JSON files.
