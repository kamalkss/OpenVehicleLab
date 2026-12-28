# OVL-D4 — Implementation Report (Wave 2A + Wave 2B)

- **Task ID:** `OVL-D4` (Wave 2A Foundation + Wave 2B `MainWindow` Wiring + Audit `F-A1` Fix)
- **Branch:** `fix/ovl-d4-session-identity`
- **Base Commit (Wave 2A):** `b2f69cc` (`2a4a3bd` after merging `OVL-D3` `afda4e4`)

---

## 1. Created & Modified Files

### Wave 2A (`DesktopSessionService`, `Sessions/`, Tests & Docs)
- `src/OpenVehicleLab.Desktop/DesktopSessionService.cs`
  - Fixed `F-A1` in `ListSessionIds` (`WorkspacePaths.DatabaseFileName = "session.ovl.sqlite"` + `SessionReference.IsValidSessionId`).
  - Added `ListSessionReferences(string workspaceRoot)` returning ordered normalized `SessionReference` records.
  - Fixed `TryResolveFromDatabaseFile` to validate `WorkspacePaths.DatabaseFileName`, parent folder `"sessions"`, and `WorkspacePaths.ValidateSessionId`.
- `src/OpenVehicleLab.Desktop/Sessions/` (1 primary type per file):
  - `SessionReference.cs`, `SessionResolutionKind.cs`, `SessionResolutionResult.cs`, `SessionWorkspaceResolver.cs`, `SessionSwitchCoordinator.cs`, `SessionComparisonSelectionState.cs`, `RecurrenceBatchResult.cs`, `RecurrenceBatchRunner.cs`.

### Wave 2B (`MainWindow` UI Wiring & STA Integration Tests)
- `src/OpenVehicleLab.Desktop/MainWindow.xaml`
  - Bound `SessionSelector`, `CompareSessionASelector`, and `CompareSessionBSelector` to `DisplayMemberPath="EffectiveDisplayLabel"`.
  - Added `Workspace` column (`TargetNullValue='(missing / legacy)'`) to `VehicleHistoryGrid`.
  - Hooked `CompareSessionsSignalSelector.SelectionChanged` to `CompareSessionSelector_Changed` and wrapped comparison selector controls in a `WrapPanel` so workspace-qualified labels remain accessible at `1020px` minimum window width.
  - Preserved all existing `x:Name` identifiers used by `DesktopReplaySmoke.cs` and `WindowAndMonitorLifecycleTests.cs`.
- `src/OpenVehicleLab.Desktop/MainWindow.xaml.cs`
  - Completed `F-A1` UI fix in `OpenDatabaseButton_Click` / `OpenDatabaseFileAsync` using `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`).
  - Routed `OpenSessionAsync`, `OpenWorkspaceAsync`, `OpenDatabaseFileAsync`, `OpenHistorySessionButton_Click`, `SessionSelector_SelectionChanged`, `LoadSyntheticDemoSessionAsync`, `LoadSyntheticEnhancedDemoSessionAsync`, and `OpenSimulatedSessionAsync` through `SessionSwitchCoordinator` (`OpenSessionCoreAsync` + `CommitActiveSessionToUi`), guaranteeing atomic state updates only after verified load completion and reverting `SessionSelector` on failure/cancellation.
  - Updated `AssociateSessionHistoryButton_Click` to use `SessionReference.CreateHistoryAssociationEntryId` and normalized `WorkspaceRoot`.
  - Updated `RefreshHistoryAndCompareUi`, `CompareSessionSelector_Changed`, `RunSessionCompareButton_Click`, and `ResolveSessionReference` to use `SessionReference`, `SessionWorkspaceResolver`, and `SessionComparisonSelectionState`, tagging legacy entries `[AMBIGUOUS legacy]`, refusing silent cross-workspace fallback, clearing stale comparison banners/stats/charts immediately on selector/signal change, and showing `(workspaceA, sessionA)` vs `(workspaceB, sessionB)` in the comparison banner.
  - Replaced inline recurrence loop in `RefreshRecurrenceButton_Click` with `RecurrenceBatchRunner.RunAsync` (`AnalyzeFaultRecurrenceAsync`), preserving all `SkippedWarnings` on `FooterStatusText`.
  - Updated `BuildFaultCodeRows` and `UpdateSessionBanner` to label manual/pasted DTC overlays (`Manual / Pasted (...)` and `Manual/Pasted Overlay`) distinctly from newly loaded SQLite session ECU DTCs.
  - Preserved all `OVL-D3` window lifecycle hooks (`MainWindow_Closing`, `CompleteShutdownAndCloseAsync`, `ApplyShutdownOutcome`, `MainWindow_Closed`, `Dispose`, and non-blocking `MainTabs_SelectionChanged`) verbatim.
- `tests/OpenVehicleLab.Desktop.Tests/Sessions/SessionIdentityAndSwitchingTests.cs`
  - Added 3 STA WPF `MainWindow` integration tests (`MainWindowStaOpenSessionFailurePreservesActiveSessionSelectorWorkspaceAndReport`, `MainWindowStaDuplicateRun1AcrossTwoWorkspacesStayDistinctInHistoryAndCompareAndClearOnChange`, `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs`).
- `docs/implementation/OVL-D4/`: Updated `04`, `05`, and added `10_ACCEPTANCE_REPORT.md` & `11_NEXT_TASK_PROPOSAL.md`.

---

## 2. Boundary Compliance Verification

- Zero edits to `AcquisitionMonitor.xaml*`, `Acquisition/`, `Lifecycle/`, `Local*`, `OpenVehicleLab.Core/`, `.csproj`, `.slnx`, or `docs/audit/`.
- Gate `G0` offline-only posture intact; zero physical serial port opens, CAN TX, flashing, or hardware calls.
