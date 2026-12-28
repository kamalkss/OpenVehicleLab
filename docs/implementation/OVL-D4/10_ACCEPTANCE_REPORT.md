# OVL-D4 — Acceptance Report

- **Task ID:** `OVL-D4` — Session Identity, Workspace Resolution, Atomic Switching & Audit `F-A1` Remediation
- **Branch:** `fix/ovl-d4-session-identity`
- **Merge Base (Post-D3):** `2a4a3bd`
- **Task Status:** **Software Verified (Ready for Owner Review / Wave 2C Handoff)**
- **Safety Gate Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**.

---

## 1. Acceptance Criteria Checklist

| Criterion | Status | Evidence |
|---|---|---|
| `F-A1`: `DesktopSessionService` & `MainWindow.OpenDatabaseButton_Click` use `WorkspacePaths.DatabaseFileName` (`session.ovl.sqlite`) & `ValidateSessionId` | **Pass** | `ListSessionIdsAndReferencesDiscoverSessionOvlSqliteAndIgnoreLegacyFilename`, `TryResolveFromDatabaseFileAcceptsSessionOvlSqliteAndRejectsWrongFilenamesOrInvalidLayouts`, `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs` |
| Unambiguous `(NormalizedWorkspaceRoot, SessionId)` identity & collision-free history association IDs | **Pass** | `SessionReference.CreateHistoryAssociationEntryId`, `IdenticalSessionIdsAcrossDistinctWorkspacesRemainSeparateAndRefuseUnqualifiedAmbiguity`, `LocalVehicleHistoryStoreDistinctWorkspacesWithSameSessionIdNeverCollide` |
| Different evidence under identical `run1` names loads exact targeted workspace without cross-contamination | **Pass** | `DifferentEvidenceUnderIdenticalSessionIdsLoadsExactTargetedWorkspaceEvidence` |
| Refusal of ambiguous legacy entries (`WorkspaceRoot == null`) & missing workspaces (`WorkspaceMissing`) without silent cross-workspace fallback | **Pass** | `SessionWorkspaceResolverRefusesLegacyAmbiguousReferenceWithCandidatesList`, `SessionWorkspaceResolverReturnsWorkspaceMissingWhenTargetDirectoryIsAbsent`, `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs` |
| Atomic generation-guarded `SessionSwitchCoordinator` wired into `MainWindow` (failed/superseded open preserves active session A & selector) | **Pass** | `SessionSwitchCoordinatorFailedOpenLeavesPreviousActiveSessionIntact`, `SessionSwitchCoordinatorDelayedOpenSupersededByNewerRequestIgnoresLateReturn`, `SessionSwitchCoordinatorConcurrentSelectionChangesCommitOnlyWinningRequest`, `MainWindowStaOpenSessionFailurePreservesActiveSessionSelectorWorkspaceAndReport` |
| Immediate comparison invalidation on selector/signal change & delayed-result guard + workspace-qualified banner | **Pass** | `SessionComparisonSelectionStateInvalidatesImmediatelyOnSelectorOrSignalChangeAndRejectsDelayedStaleResult`, `MainWindowStaDuplicateRun1AcrossTwoWorkspacesStayDistinctInHistoryAndCompareAndClearOnChange` |
| `RecurrenceBatchRunner` deduplicates by `(NormalizedWorkspaceRoot, SessionId)` and aggregates all `SkippedWarnings` | **Pass** | `RecurrenceBatchRunnerDeduplicatesByWorkspaceAndSessionIdAndPreservesAllSkippedWarnings`, `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs` |
| Manual/pasted DTC overlay visibly labeled separately from SQLite session ECU DTCs | **Pass** | `BuildFaultCodeRows`, `UpdateSessionBanner`, `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs` |
| `OVL-D3` window shutdown & non-blocking tab switching preserved | **Pass** | All 8 `WindowAndMonitorLifecycleTests` and `DesktopReplaySmoke.cs` passed (`Exit 0`) |
| Zero warnings / errors across Release solution build & `OpenVehicleLab.Desktop.Tests` | **Pass** | `dotnet build` (`0` warnings, `0` errors) and `dotnet test OpenVehicleLab.Desktop.Tests` (`50/50` passed) |

---

## 2. Explicit Non-Claims & Remaining Limitations

1. **Physical Safety Gates (`G1`–`G5`):** Zero hardware, serial port, CAN bus, or vehicle connections were made.
2. **Sidecar Error Boundaries (`F-D5`):** `MainWindow` still calls `_noteStore`, `_guidedStore`, and `_historyStore` without full `LocalContextStorageException` recovery handling; this is scoped for Wave 2C (`OVL-D5`).
3. **`Core/FaultRecurrenceAnalyzer`:** `OpenVehicleLab.Core` was untouched per task scope; `FaultRecurrenceSummary.DistinctSessionCount` inside `Core` still counts distinct `Report.SessionId` strings while `RecurrenceBatchResult.AnalyzedSessions` and `LoadedSessionCount` track exact `(NormalizedWorkspaceRoot, SessionId)` counts.
