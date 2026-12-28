# OVL-S3 — Next Authorized Task Proposal

- **Recommended Next Task:** `OVL-D5` (or Desktop UI Hardening `OVL-D1`–`OVL-D5`) — **Surface `LocalContextStorageException` & Harden Desktop Sidecar Error Boundaries**
- **Priority:** `P1` (Desktop shell resilience — remediates audit finding `F-D5`)
- **Hardware Dependency:** None (offline WPF software only; Gate `G0` scope)

---

## 1. Rationale

With `OVL-S3` complete, `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, and `LocalResearchNoteStore` now serialize cross-process mutations, enforce bounded reads, and throw typed `LocalContextStorageException` errors (`LockTimeout`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `PermissionDenied`, `Cancelled`, `IoFailure`) instead of silently corrupting or overwriting files.

However, `MainWindow.xaml.cs` was intentionally excluded from `OVL-S3` scope and still calls `_noteStore.SaveNote`, `_noteStore.DeleteNote`, `_guidedStore.Save`, and `_historyStore.LoadForVehicle` / `Upsert` / `Delete` without catching `LocalContextStorageException` (audit finding `F-D5`).

## 2. Proposed Next Scope (`OVL-D5`)

1. Add clean UI error-handling boundaries in `MainWindow.xaml.cs` around all `_noteStore`, `_guidedStore`, and `_historyStore` reads and writes so `LocalContextStorageException` displays an actionable status/dialog message while preserving user-entered form edits without crashing the desktop shell.
2. Add tests covering Desktop recovery behavior for malformed, oversized, read-only, and lock-timed-out sidecar files.
