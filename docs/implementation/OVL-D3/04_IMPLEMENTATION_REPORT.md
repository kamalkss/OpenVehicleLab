# OVL-D3 — Implementation Report (Wave 1 Foundation + Wave 2A UI & Shutdown Wiring)

- **Task ID:** `OVL-D3` (Wave 1 + Wave 2A)
- **Branch:** `fix/ovl-d3-application-lifecycle`
- **Base Commit (Wave 2A):** `877dcd6` (`b2f69cc` + `OVL-D1` / `OVL-S1` / `OVL-S3` Wave 1 integration)

---

## 1. Summary of Created & Modified Files

### Wave 1 Foundation (`src/OpenVehicleLab.Desktop/Lifecycle/`)
1. **[`AcquisitionLifecycleState.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleState.cs):**
   - Defines the 10-state window-owned lifecycle enum (`Idle`, `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed`) with explicit XML documentation mapping every state to `ElmAcquisitionState` and `RecordingCoordinator` (`RuntimeSessionState`).
2. **[`AcquisitionShutdownOutcome.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionShutdownOutcome.cs):**
   - Defines the immutable shutdown result record (`StateAtShutdownStart`, `FinalState`, `CompletedWithinBudget`, `FinalizationConfirmed`, `RequiresRecoveryInspection`, `SessionId`, `RecordingResult`, `FailureDetail`).
3. **[`AcquisitionLifecycleSnapshot.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleSnapshot.cs):**
   - Defines the immutable point-in-time snapshot record (`State`, `AdapterState`, `Generation`, `IsConnected`, `IsRecording`, `IsStopInProgress`, `IsUiAttached`, adapter identity/protocol/discovery data, `ActiveSessionId`, `ActiveWorkspaceRoot`, `LastResult`, `LastError`, `ObservationCount`, `LastObservationUtc`, `RecentObservations`, `CapturedDtcLabels`).
4. **[`IAcquisitionSessionRunner.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/IAcquisitionSessionRunner.cs):**
   - Defines the single-owner `IAsyncDisposable` execution seam between `AcquisitionLifecycleController` and concrete adapter/storage orchestration.
5. **[`ElmAcquisitionSessionRunner.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/ElmAcquisitionSessionRunner.cs):**
   - Concrete offline-only adapter bridging `ElmAcquisitionSession` (defaulting to `SyntheticElmTranscriptScenario.CreateDefaultTransport(chunkSize: 9)`) and `RecordingCoordinator.RecordAsync` over `SqliteSessionStore`.
   - Ensures `ElmObservationSource.DisposeAsync()` always runs in `finally` and unused transports created before session ownership are disposed on failure.
6. **[`AcquisitionLifecycleController.cs`](../../../src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleController.cs):**
   - Window-owned `IAsyncDisposable` lifecycle coordinator enforcing single-owner `_activeOperationCts`/`_activeWorkerTask`, monotonic `_generation`, overlapping-request rejection, idempotent `StopRecordingAsync()`, `AttachUi()`/`DetachUi()` separation with bounded buffers (`MaxBufferedObservationsPerOperation = 120`, `MaxCapturedDtcLabels = 256`), and bounded non-blocking `ShutdownAsync(TimeSpan, CancellationToken)` with deferred late-fault cleanup.
   - Wave 2A refinement: exposes `internal Task? LastRecordingWorkerTask` so `AcquisitionMonitor.ActiveRecordingTask` can observe worker exit race-free without modifying public contracts.

### Wave 2A UI & Window Shutdown Wiring (`src/OpenVehicleLab.Desktop/`)
7. **[`AcquisitionMonitor.xaml.cs`](../../../src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml.cs):**
   - Replaced legacy `_session` / `_recordingCts` / `_recordingTask` fields and `Unloaded += DisposeSessionSafeAsync` with `ElmAcquisitionSessionRunner` + `AcquisitionLifecycleController` as the single lifecycle/cancellation/worker owner.
   - Wired `Loaded` (`_controller.AttachUi()` + full `ResyncFromControllerSnapshot` of channels, live rolling history, DTC labels, `_ageRefreshTimer`, and `AcquisitionTruthfulnessTracker`) and `Unloaded` (stops UI-only `_ageRefreshTimer` and calls `_controller.DetachUi()` without cancelling or stopping active recordings).
   - Preserved 100% of `OVL-D1` contracts (`AcquisitionTruthfulnessTracker`, `AcqFinalizationText`, `AcqPersistenceText`, `AcqQualityText`, `AcqProvenanceText`, navigation button gating, `"STALE:"` prefix, and internal test seams `CurrentStatus`, `StatusChanged`, `TransportFactory`, `SessionStoreFactory`, `ActiveRecordingTask`).
   - Marshals controller `SnapshotChanged` and `ObservationReceived` events via `Dispatcher.BeginInvoke` guarded by `_disposed`, `IsUiAttached`, controller `Generation`, and `_uiTerminalGeneration`.
   - Exposes `public Task<AcquisitionShutdownOutcome> ShutdownAsync(TimeSpan timeout, CancellationToken cancellationToken = default)` and synchronous-safe `Dispose()` triggering fire-and-forget bounded shutdown with fault observation.
8. **[`MainWindow.xaml.cs`](../../../src/OpenVehicleLab.Desktop/MainWindow.xaml.cs):**
   - Scoped strictly to window lifecycle (`Closing`, `Closed`, `Dispose`, and `SimulatorMonitor` shutdown/disposal).
   - `MainWindow_Closing` invokes `SimulatorMonitor.ShutdownAsync(AcquisitionShutdownTimeout)`:
     - When an active async lifecycle operation is running (task not synchronously completed), cancels `Closing` once (`e.Cancel = true`), disables re-entrant controls (`_isShuttingDown = true`, `MainTabs.IsEnabled = false`, `SimulatorMonitor.IsEnabled = false`), awaits `ShutdownAsync` with `ConfigureAwait(true)` without blocking the WPF Dispatcher, records `LastShutdownOutcome`, displays/traces `ShutdownWarning` on `FooterStatusText` if `RequiresRecoveryInspection == true`, marks `_shutdownCompleted = true`, and invokes `Close()` on the dispatcher.
     - When idle/already completed, completes synchronously without cancelling `Closing`.
   - Keeps `Dispose()` synchronous-safe (`_activeLoadCts?.Cancel(); _activeLoadCts?.Dispose(); SimulatorMonitor.Dispose();`) for `Closed` and `using var window = new MainWindow()`.

### Test Suites (`tests/OpenVehicleLab.Desktop.Tests/Lifecycle/`)
9. **[`AcquisitionLifecycleControllerTests.cs`](../../../tests/OpenVehicleLab.Desktop.Tests/Lifecycle/AcquisitionLifecycleControllerTests.cs):**
   - 15 deterministic NUnit lifecycle controller and `ElmAcquisitionSessionRunner` integration tests.
10. **[`WindowAndMonitorLifecycleTests.cs`](../../../tests/OpenVehicleLab.Desktop.Tests/Lifecycle/WindowAndMonitorLifecycleTests.cs):**
    - 7 `[Apartment(ApartmentState.STA)]` WPF integration tests verifying `MainWindow.Closing` non-blocking async drain/finalization, `TabControl` `Unloaded`/`Loaded` tab switching during recording and post-completion, `Closing` during `Connecting`, `Closing` during `Starting`, bounded shutdown timeout (`RequiresRecoveryInspection`) + late-callback suppression, and synchronous `using var window = new MainWindow()` disposal.

---

## 2. Scope & Boundary Verification

- Untouched: `AcquisitionMonitor.xaml`, `DesktopSessionService.cs`, `Local*` stores, `OpenVehicleLab.Core`, `OpenVehicleLab.Desktop.csproj`, `OpenVehicleLab.slnx`, `docs/audit/`, and `MainWindow.xaml.cs` replay/history/compare/notes/navigation methods.
