# OVL-D5 — Task Overview: Recoverable Local Context Storage Errors (Wave 2C)

- **Task ID:** `OVL-D5` (`F-D5` Remediation — Recoverable Local Context Storage Errors)
- **Branch:** `fix/ovl-d5-recoverable-context-errors`
- **Base Commit:** `bc0bad6`
- **Priority:** `P1` (Desktop shell resilience & user edit preservation — remediates audit finding `F-D5`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) accepted; physical gates `G1`–`G5` remain **Unpassed**. Strictly offline synthetic/scripted software only — zero serial port opens, flashing, CAN TX, or vehicle connections.

---

## 1. Repository State & Wave 2C Isolation

1. **Isolated Worktree & Branch:** `<repo>\.wt\d5` on branch `fix/ovl-d5-recoverable-context-errors`, branched at `bc0bad6`.
2. **Owned Files (`OVL-D5`):**
   - `src/OpenVehicleLab.Desktop/Context/ContextStorageOperationResult.cs`
   - `src/OpenVehicleLab.Desktop/Context/DesktopContextStorageCoordinator.cs`
   - `src/OpenVehicleLab.Desktop/MainWindow.xaml.cs`
   - `tests/OpenVehicleLab.Desktop.Tests/Context/RecoverableContextStorageTests.cs`
   - `docs/implementation/OVL-D5/00_TASK_OVERVIEW.md` through `11_NEXT_TASK_PROPOSAL.md`
3. **Prohibited Files Untouched:** `LocalVehicleHistoryStore.cs`, `LocalGuidedInvestigationStore.cs`, `LocalResearchNoteStore.cs`, `AtomicLockedJsonFile.cs`, `AcquisitionMonitor*`, `DesktopSessionService.cs`, `OpenVehicleLab.Core/`, `.csproj`, `.slnx`, `docs/audit/`.

---

## 2. Problem Summary (`F-D5`)

In `bc0bad6`, `OVL-S3` hardened `LocalResearchNoteStore`, `LocalVehicleHistoryStore`, and `LocalGuidedInvestigationStore` to throw typed `LocalContextStorageException` errors (`LockTimeout`, `Cancelled`, `PermissionDenied`, `FileTooLarge`, `MalformedJson`, `InvalidContent`, `IoFailure`) rather than silently overwriting or deleting damaged sidecars. However, `MainWindow.xaml.cs` only caught exceptions in `ReloadResearchNotesGrid()` and called `_noteStore.SaveNote`/`DeleteNote`, `_historyStore.LoadForVehicle`/`Upsert`/`Delete`, and `_guidedStore.FindMatch`/`Save` directly—allowing sidecar failures to escape UI handlers, interrupt startup/tab navigation, or clear user form edits.

---

## 3. Objectives & Scope

1. Introduce `ContextStorageOperationResult<T>` and `DesktopContextStorageCoordinator` classifying all 7 `LocalContextStorageErrorKind` values plus `IOException`, `UnauthorizedAccessException`, `JsonException`, and `OperationCanceledException` into actionable user messages while allowing programming defects (`ArgumentException`, `InvalidOperationException`, `InvalidCastException`, `IndexOutOfRangeException`, `OutOfMemoryException`) to propagate.
2. Route all `_noteStore`, `_historyStore`, and `_guidedStore` load/save/delete calls in `MainWindow.xaml.cs` through `DesktopContextStorageCoordinator`.
3. Never delete, quarantine, reset, or overwrite damaged or oversized user JSON sidecars.
4. Preserve all user form edits (`Note*`, `HistoryEvent*`, `Guided*`) on failed save/delete and keep SQLite session replay/evidence completely functional even when all sidecars are damaged.
5. Verify all 10 required operational, STA WPF, and negative-path scenarios in `RecoverableContextStorageTests.cs`.
