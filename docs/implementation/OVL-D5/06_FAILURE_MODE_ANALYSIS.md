# OVL-D5 — Failure Mode Analysis

- **Task ID:** `OVL-D5`

---

## 1. Failure Modes & Mitigations

| # | Failure Mode | Baseline (`F-D5`) | Wave 2C Mitigation |
|---|---|---|---|
| FM-1 | Malformed JSON in `research-notes.json`, `vehicle-history.json`, or `guided-investigations.json` during startup or tab selection | Unhandled `LocalContextStorageException` crashed `MainWindow` constructor (`RenderReport` -> `RefreshHistoryAndCompareUi`) or `FaultCodesGrid_SelectionChanged` | `DesktopContextStorageCoordinator.Execute` catches `LocalContextStorageException` (`MalformedJson`) cleanly, keeps damaged files byte-for-byte intact, and surfaces `LOAD ERROR` status |
| FM-2 | Oversized sidecar (`> MaxReadBytes`) | Unhandled `FileTooLarge` exception during load or save | Caught and reported as `File Too Large` without truncating, deleting, or overwriting the file |
| FM-3 | Contended `.lock` file (`LockTimeout`) | Unhandled `LockTimeout` exception on Save/Delete/Load | Caught and reported as `Is Locked`, retaining all form edits and selections for immediate retry once the lock clears |
| FM-4 | Failed Save clears user's typed note/history/guided text | Form clearing ran unconditionally or failed before handling | Form textboxes (`NoteTitleBox`, `NoteUrlBox`, `NoteFindingBox`, `NoteBodyBox`, `HistoryEventTitleBox`, `HistoryEventDateBox`, `HistoryEventDtcsBox`, `GuidedConclusionBox`) are cleared ONLY on `Succeeded == true` |
| FM-5 | Healthy store load hides another store's startup load failure | Subsequent `RefreshHistoryAndCompareUi` or `CommitActiveSessionToUi` overwrote `FooterStatusText` | `_notesLoadWarning`, `_historyLoadWarning`, and `_guidedLoadWarning` are tracked separately and aggregated by `TryGetActiveContextWarningSummary()` |
| FM-6 | Damaged JSON sidecars disrupt SQLite session replay | Startup crash or `RefreshHistoryAndCompareUi` crash blocked SQLite replay | SQLite replay, `FaultCodesGrid`, `SensorsGrid`, `RawEvidenceGrid`, `GuidedHypothesesGrid`, and `CompareSession*Selector` (from workspace sessions) continue functioning normally |
| FM-7 | Broad `catch (Exception)` masks programming defects | Broad catch could hide `ArgumentException` / `InvalidCastException` / `NullReferenceException` | `DesktopContextStorageCoordinator` catches ONLY `LocalContextStorageException`, `UnauthorizedAccessException`, `JsonException`, `IOException`, and `OperationCanceledException` |
