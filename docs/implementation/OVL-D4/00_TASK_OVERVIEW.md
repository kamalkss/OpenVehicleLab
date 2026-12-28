# OVL-D4 — Task Overview: Session Identity, Resolution & Switching Foundation (Wave 2A)

- **Task ID:** `OVL-D4` (Wave 2A Foundation + Audit `F-A1` Remediation)
- **Branch:** `fix/ovl-d4-session-identity`
- **Base Commit:** `b2f69cc`
- **Priority:** `P1` (Desktop session identity integrity & async switching correctness — remediates `F-A1` and lays the Wave 2A foundation for `F-D4`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) accepted; physical gates `G1`–`G5` remain **Unpassed**. Strictly offline synthetic/scripted SQLite workspaces only — zero serial port opens, flashing, CAN TX, or vehicle connections.

---

## 1. Repository State & Wave 2A Isolation

1. **Isolated Worktree & Branch:** `<repo>\.wt\d4` on branch `fix/ovl-d4-session-identity`, branched at `b2f69cc`.
2. **Wave 2A Isolation Boundary:**
   - **Owned files (`Wave 2A`):**
     - `src/OpenVehicleLab.Desktop/DesktopSessionService.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionReference.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionResolutionKind.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionResolutionResult.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionWorkspaceResolver.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionSwitchCoordinator.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/SessionComparisonSelectionState.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/RecurrenceBatchResult.cs`
     - `src/OpenVehicleLab.Desktop/Sessions/RecurrenceBatchRunner.cs`
     - `tests/OpenVehicleLab.Desktop.Tests/Sessions/SessionIdentityAndSwitchingTests.cs`
     - `docs/implementation/OVL-D4/00_TASK_OVERVIEW.md` through `09_ENGINEERING_LEARNING_GUIDE.md`
   - **Explicitly deferred to Wave 2B/2C (prohibited in Wave 2A):** `MainWindow.xaml.cs`, `MainWindow.xaml`, `AcquisitionMonitor*`, `OpenVehicleLab.Core/`, `.csproj`, `.slnx`, and `docs/audit/`.

---

## 2. Problem Summary (`F-A1` & `F-D4`)

In the baseline desktop implementation (`b2f69cc`):
- **`F-A1` (High):** `DesktopSessionService.ListSessionIds` checked for `"session.sqlite"` instead of `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`), and `DesktopSessionService.TryResolveFromDatabaseFile` did not verify the filename or `WorkspacePaths.ValidateSessionId`, while `MainWindow.OpenDatabaseButton_Click` (`MainWindow.xaml.cs:147-159`) still filters for `session.sqlite` (deferred to Wave 2B).
- **`F-D4` (High):**
  - Session selectors and comparison dropdowns operated on bare `string` session IDs rather than `(NormalizedWorkspaceRoot, SessionId)` pairs, collapsing duplicate session IDs across distinct workspaces.
  - `MainWindow.AssociateSessionHistoryButton_Click` (`MainWindow.xaml.cs:1708`) wrote `EntryId: $"sess-{sessionId}"`, causing two workspaces with the same `SessionId` (for example `run1`) to overwrite each other in `LocalVehicleHistoryStore.Upsert`.
  - `MainWindow.ResolveWorkspaceForSession` (`MainWindow.xaml.cs:1959-1969`) silently fell back to the first matching history entry or `_activeWorkspace` across workspaces.
  - `MainWindow.OpenSessionAsync` / `PopulateWorkspaceSessions` could leave mismatched selector/workspace UI or overwrite/race state if an async open failed or was superseded.
  - `MainWindow.CompareSessionSelector_Changed` (`MainWindow.xaml.cs:1841-1844`) was a no-op, leaving stale `SessionComparisonResult` data visible after selector changes.
  - `MainWindow.RefreshRecurrenceButton_Click` (`MainWindow.xaml.cs:1802-1839`) deduplicated by bare `SessionId`, silently dropped legacy entries without `WorkspaceRoot`, and overwrote skipped-session error messages on `FooterStatusText`.

---

## 3. Wave 2A Objectives & Scope

1. Fix `F-A1` in `DesktopSessionService.cs` (`ListSessionIds`, `ListSessionReferences`, `TryResolveFromDatabaseFile` using `WorkspacePaths.DatabaseFileName` and `WorkspacePaths.ValidateSessionId`).
2. Introduce unambiguous `(NormalizedWorkspaceRoot, SessionId)` session identity (`SessionReference`), workspace-qualified history entry IDs (`sess-{16hex}-{sessionId}`), and explicit legacy ambiguity representation (`IsLegacyAmbiguous`).
3. Implement `SessionWorkspaceResolver` with explicit `SessionResolutionResult` (`Resolved`, `Ambiguous`, `WorkspaceMissing`, `NotFound`) and zero silent cross-workspace fallback.
4. Implement `SessionSwitchCoordinator` with monotonic generation tracking, linked `CancellationTokenSource` cancellation for superseded opens, and atomic publication preserving the previous `ActiveSession` on failure or cancellation.
5. Implement `SessionComparisonSelectionState` with immediate cache invalidation on selector/signal changes and stale delayed-comparison rejection.
6. Implement `RecurrenceBatchRunner` and `RecurrenceBatchResult` deduplicating strictly by `(NormalizedWorkspaceRoot, SessionId)` and accumulating all skipped/unavailable session warnings into `ImmutableArray<string> SkippedWarnings`.
7. Verify all 11+ `F-D4` and `F-A1` scenarios deterministically in `SessionIdentityAndSwitchingTests.cs`.
