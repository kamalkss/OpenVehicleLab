# OVL-D3 — Task Overview: Window-Owned Acquisition Lifecycle Foundation (Wave 1)

- **Task ID:** `OVL-D3` (Wave 1 Foundation)
- **Branch:** `fix/ovl-d3-application-lifecycle`
- **Base Commit:** `1fe8a88`
- **Priority:** `P1` (Desktop UI stability & lifecycle integrity — remediates audit finding `F-D3`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) accepted; physical gates `G1`–`G5` unpassed. Strictly offline synthetic/scripted software only — zero serial port opens, flashing, CAN TX, or vehicle connections.

---

## 1. Repository State & Wave Isolation

1. **Isolated Worktree & Branch:** `<repo>\.wt\d3` on branch `fix/ovl-d3-application-lifecycle`, branched at `1fe8a88`.
2. **Wave 1 Isolation Boundary:**
   - **Owned files (`Wave 1`):**
     - `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleState.cs`
     - `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionShutdownOutcome.cs`
     - `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleSnapshot.cs`
     - `src/OpenVehicleLab.Desktop/Lifecycle/IAcquisitionSessionRunner.cs`
     - `src/OpenVehicleLab.Desktop/Lifecycle/ElmAcquisitionSessionRunner.cs`
     - `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleController.cs`
     - `tests/OpenVehicleLab.Desktop.Tests/Lifecycle/AcquisitionLifecycleControllerTests.cs`
     - `docs/implementation/OVL-D3/00_TASK_OVERVIEW.md` through `09_ENGINEERING_LEARNING_GUIDE.md`
   - **Explicitly deferred to Wave 2 (prohibited in Wave 1):** `AcquisitionMonitor.xaml.cs`, `AcquisitionMonitor.xaml`, `MainWindow.xaml.cs`, `OpenVehicleLab.Desktop.csproj`, `OpenVehicleLab.slnx`, and `docs/audit/`.

---

## 2. Problem Summary (`F-D3`)

In the baseline desktop implementation (`1fe8a88`):
- `AcquisitionMonitor` directly owns `_session` (`ElmAcquisitionSession`), `_recordingCts`, and `_recordingTask`, and hooks `Unloaded += async (_, _) => await DisposeSessionSafeAsync()`.
- Switching tabs in `MainWindow` triggers `UserControl.Unloaded` on the visual view, destroying or racing an active session.
- `AcquisitionMonitor.Dispose()` cancels `_recordingCts` and disposes it synchronously without awaiting `_recordingTask` drain/finalization.
- `MainWindow.Closed` invokes `SimulatorMonitor.Dispose()` synchronously on the UI thread without a bounded asynchronous drain/finalization wait or recovery-inspection signaling when a worker exceeds budget.
- No monotonic generation token or UI attach/detach separation exists to suppress late callbacks from superseded or disposed runs.

---

## 3. Wave 1 Objectives & Scope

1. Introduce a window-owned, race-free `AcquisitionLifecycleController` (`IAsyncDisposable`) covering the exact 10 states: `Idle`, `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed`.
2. Define explicit, non-contradictory mappings between `AcquisitionLifecycleState`, `ElmAcquisitionState`, and `RecordingCoordinator` (`RuntimeSessionState`).
3. Define `IAcquisitionSessionRunner` and `ElmAcquisitionSessionRunner` bridging `ElmAcquisitionSession` + `RecordingCoordinator.RecordAsync` without modifying `OpenVehicleLab.Core`.
4. Enforce single-owner `CancellationTokenSource` + worker `Task` + monotonic generation tracking, overlapping request rejection, idempotent `StopRecordingAsync()`, tab attach/detach separation (`IsUiAttached`), generation/disposal callback suppression, and bounded non-blocking `ShutdownAsync(TimeSpan)` returning `AcquisitionShutdownOutcome` with late-fault observation.
5. Verify all 13 deterministic lifecycle test scenarios plus overlapping-request and offline `ElmAcquisitionSessionRunner` SQLite integration coverage in `AcquisitionLifecycleControllerTests.cs`.
