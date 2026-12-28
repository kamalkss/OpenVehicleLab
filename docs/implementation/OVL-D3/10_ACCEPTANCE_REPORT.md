# OVL-D3 — Acceptance Report (Wave 1 + Wave 2A)

- **Task ID:** `OVL-D3` (`F-D3` — Window-Owned Acquisition Lifecycle & Bounded Non-Blocking Shutdown)
- **Branch:** `fix/ovl-d3-application-lifecycle`
- **Base Commit (Wave 2A):** `877dcd6`
- **Status:** **Software Verified (Ready for Wave 2B / Independent Review & Integration)**
- **Safety Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**. Zero serial port opens, flashing, CAN TX, or vehicle connections.

---

## 1. Acceptance Criteria Checklist

| Criterion | Status | Evidence |
|---|---|---|
| Single window-owned 10-state lifecycle controller (`Idle`..`Disposed`) with orthogonal `ElmAcquisitionState` & `RuntimeSessionState` mapping | **Pass** | `AcquisitionLifecycleState.cs`, `AcquisitionLifecycleController.cs`, `ElmAcquisitionSessionRunner.cs` |
| `AcquisitionMonitor` delegates lifecycle/cancellation/worker ownership to `AcquisitionLifecycleController`; `Unloaded` only detaches UI & timer; `Loaded` re-attaches & resyncs | **Pass** | `AcquisitionMonitor.xaml.cs` + `TabSwitchUnloadAndReloadDuringRecordingKeepsRecordingRunningAndResyncsCompletedState`, `TabSwitchUnloadAndReloadMidRecordingResumesLiveUpdatesAndTimer` |
| All `OVL-D1` truthfulness contracts, banners, button gating, `"STALE:"` prefix, and test seams preserved | **Pass** | `AcquisitionTruthfulnessTests` (`11/11` passed) + `DesktopReplaySmoke.cs` (exit `0`) |
| `MainWindow.Closing` cancels once when active, awaits bounded `ShutdownAsync` without deadlocking WPF Dispatcher, surfaces `RequiresRecoveryInspection` warning, and closes cleanly | **Pass** | `MainWindow.xaml.cs` + `ClosingMainWindowDuringActiveRecordingCancelsDrainsFinalizesAndClosesWithoutDeadlock`, `ClosingMainWindowDuringConnectingCancelsConnectAndClosesCleanly`, `ClosingMainWindowDuringStartingCancelsStartupAndClosesCleanly`, `ClosingMainWindowOnShutdownTimeoutSurfacesRecoveryWarningAndIgnoresLateCallbacks` |
| `MainWindow.Dispose()` remains synchronous-safe for `Closed` and `using var window = new MainWindow()` | **Pass** | `UsingMainWindowDisposeIsSynchronousSafe` |
| Zero warnings / zero errors (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`) and `CoreDependencyGuardTests` clean | **Pass** | Solution Release build: `0 Warning(s), 0 Error(s)`; `CoreDependencyGuardTests`: `7/7` passed; `OpenVehicleLab.Desktop.Tests`: `34/34` passed |

---

## 2. Explicit Non-Claims & Remaining Scope

1. **Physical Hardware Gates Unpassed:** Physical gates `G1`–`G5` remain unpassed; all verification used offline synthetic/scripted transports and temporary SQLite workspaces.
2. **`MainWindow.MainTabs_SelectionChanged` Guard Untouched:** Per Wave 2A scope boundaries restricting edits in `MainWindow.xaml.cs` strictly to window lifecycle (`Closing`/`Closed`/`Dispose`), `MainTabs_SelectionChanged` and `SetMonitorMode` still retain their pre-existing user confirmation prompt when switching away from `MonitorTab` in `MainWindow` during recording; `AcquisitionMonitor` itself is verified safe under real WPF `TabControl` `Unloaded`/`Loaded` transitions.
3. **`OVL-D2` Follow-Up:** Per-channel/per-ECU observation freshness and empty-filter clearing (`F-D2`) remain for Wave 2B (`OVL-D2`) on top of the integrated `OVL-D1` + `OVL-D3` surface.
4. **Owner & Independent Review:** Independent adversarial review and explicit owner authorization remain required before merging `fix/ovl-d3-application-lifecycle` into `main`.
