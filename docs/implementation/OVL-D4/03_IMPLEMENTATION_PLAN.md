# OVL-D4 — Implementation Plan (Wave 2A & Wave 2B Handoff)

- **Task ID:** `OVL-D4`
- **Current Phase:** Wave 2A (Foundation + `F-A1` Fix + Unit/Integration Tests)

---

## 1. Wave 2A Execution Steps (Completed in This Branch)

1. **Fix Audit `F-A1` in `DesktopSessionService.cs`:**
   - Replace hardcoded `"session.sqlite"` in `ListSessionIds` with `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`) and guard directory names with `SessionReference.IsValidSessionId`.
   - Add `ListSessionReferences(string workspaceRoot)` returning ordered `SessionReference` instances.
   - Tighten `TryResolveFromDatabaseFile` to validate `WorkspacePaths.DatabaseFileName`, parent folder `"sessions"`, and `WorkspacePaths.ValidateSessionId`, returning normalized `workspaceRoot`.
2. **Create `src/OpenVehicleLab.Desktop/Sessions/` One-Type-Per-File Components:**
   - `SessionReference.cs`
   - `SessionResolutionKind.cs`
   - `SessionResolutionResult.cs`
   - `SessionWorkspaceResolver.cs`
   - `SessionSwitchCoordinator.cs`
   - `SessionComparisonSelectionState.cs`
   - `RecurrenceBatchResult.cs`
   - `RecurrenceBatchRunner.cs`
3. **Create Deterministic NUnit Coverage (`SessionIdentityAndSwitchingTests.cs`):**
   - Cover all 11 `F-D4` scenarios and `F-A1` discovery/resolution checks without arbitrary sleeps or physical hardware.
4. **Verify Build, Desktop Tests, and Replay Smoke:**
   - `dotnet restore --locked-mode`
   - `dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1`
   - `dotnet test tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1`
   - `dotnet run --file tests\DesktopReplaySmoke.cs -c Release`

---

## 2. Deferred Wave 2B Wiring Plan (`MainWindow.xaml.cs` — After `D3` Merge)

Once `OVL-D3` Wave 2 merges into `MainWindow.xaml.cs`, Wave 2B will wire these Wave 2A components into `MainWindow`:
1. Update `MainWindow.OpenDatabaseButton_Click` (`MainWindow.xaml.cs:147-159`) filter and error text from `session.sqlite` to `WorkspacePaths.DatabaseFileName` (`session.ovl.sqlite`).
2. Replace bare `string` items in `SessionSelector`, `CompareSessionASelector`, and `CompareSessionBSelector` with `SessionReference` items (displaying `EffectiveDisplayLabel`).
3. Replace `_activeLoadCts` / `_loadGeneration` ad-hoc open logic in `OpenSessionAsync` with `SessionSwitchCoordinator` so failed or superseded opens preserve the active report and revert selector state cleanly.
4. Replace `$"sess-{_currentReport.SessionId}"` in `AssociateSessionHistoryButton_Click` with `SessionReference.CreateHistoryAssociationEntryId(_loadedSession.WorkspaceRoot, _loadedSession.SessionId)`.
5. Replace `ResolveWorkspaceForSession` with `SessionWorkspaceResolver` and display disambiguation prompts when `SessionResolutionKind.Ambiguous` is returned for legacy entries.
6. Bind `SessionComparisonSelectionState` to `CompareSessionSelector_Changed` and `CompareSessionsSignalSelector` selection changes so stale comparison charts/stats clear immediately and delayed comparisons cannot overwrite newer selections.
7. Replace inline recurrence loop in `RefreshRecurrenceButton_Click` with `RecurrenceBatchRunner.RunAsync`, surfacing all `SkippedWarnings` instead of overwriting `FooterStatusText`.
