# OVL-D5 — Implementation Plan

- **Task ID:** `OVL-D5` (Wave 2C)

---

## 1. Execution Steps

1. Create `src/OpenVehicleLab.Desktop/Context/ContextStorageOperationResult.cs` (`ContextStorageOperationResult<T>`).
2. Create `src/OpenVehicleLab.Desktop/Context/DesktopContextStorageCoordinator.cs` handling `LocalContextStorageException` (all 7 `LocalContextStorageErrorKind` values), `IOException`, `UnauthorizedAccessException`, `JsonException`, and `OperationCanceledException`, while letting programming defects propagate.
3. Update `src/OpenVehicleLab.Desktop/MainWindow.xaml.cs`:
   - Extend internal DI constructor for `LocalResearchNoteStore`, `LocalVehicleHistoryStore`, and `LocalGuidedInvestigationStore`.
   - Add `internal Action<string, string>? ErrorNotifier` test seam wired into `ShowError`.
   - Wrap all 10+ call sites of `_noteStore`, `_historyStore`, and `_guidedStore` through `DesktopContextStorageCoordinator`.
   - Retain all user form inputs on failed saves/deletes and preserve context load warnings across startup and SQLite session open.
4. Implement all 10 scenarios in `tests/OpenVehicleLab.Desktop.Tests/Context/RecoverableContextStorageTests.cs`.
5. Run locked restore, Release solution build, `Desktop.Tests`, `Core.Tests`, and `DesktopReplaySmoke.cs`, then commit cleanly on `fix/ovl-d5-recoverable-context-errors`.
