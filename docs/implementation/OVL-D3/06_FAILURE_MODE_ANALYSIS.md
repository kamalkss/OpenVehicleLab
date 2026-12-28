# OVL-D3 — Failure Mode Analysis (Wave 1)

- **Task ID:** `OVL-D3` (Wave 1)

---

## 1. Failure Modes Mitigated by Design

| Failure Mode | Root Cause in Legacy `AcquisitionMonitor` | Mitigation in `AcquisitionLifecycleController` | Verified By |
|---|---|---|---|
| **Tab switch destroys recording** | `AcquisitionMonitor.Unloaded` disposed `_session` and cancelled recording | `DetachUi()` only sets `_isUiAttached = false`; recording continues under controller ownership | `DetachUiDuringRecordingDoesNotStopActiveRecordingAndSuppressesUiCallbacks` |
| **Re-opened tab shows stale/empty view** | No view resync or bounded controller-owned buffer | `AttachUi()` returns immutable `AcquisitionLifecycleSnapshot` with buffered recent observations and DTC labels | `AttachUiAfterDetachedRecordingProgressResyncsSnapshotAndResumesLiveEvents` |
| **Overlapping connect/start races** | Multiple clicks could overwrite `_session` / `_recordingCts` | `_gate` rejects overlapping `ConnectAsync` / `StartRecordingAsync` / `DisconnectAsync` with `InvalidOperationException` | `OverlappingConnectOrStartRequestsAreRejected` |
| **Concurrent/repeated stop races** | Multiple `StopRecordingAsync` calls raced on `_recordingCts` and `_recordingTask` | Single `_inFlightStopTask` shared across concurrent callers and generation-guarded cleanup | `RepeatedAndConcurrentStopRequestsAreIdempotentAndShareInFlightStop` |
| **Late callback from superseded run** | No generation token; `Dispatcher.BeginInvoke` could mutate newer run's UI | Monotonic `_generation` + active-phase checks discard late callbacks from completed/superseded/disposed runs | `LateCallbacksFromSupersededOrDisposedGenerationAreSuppressed` |
| **Non-cooperative worker hangs shutdown or leaks `UnobservedTaskException`** | `Dispose()` cancelled CTS without bounded await or deferred cleanup; `ElmAcquisitionSession.DisposeAsync()` blocks on `_transportLock` | `ShutdownAsync(TimeSpan)` bounds wait via `Task.WhenAny`, returns `RequiresRecoveryInspection = true`, and chains `AttachDeferredCleanup` to observe `Exception` and dispose `_runner` after exit | `ShutdownTimeoutWithNonCooperativeWorkerReturnsRequiresRecoveryInspectionAndObservesLateFault` |
| **Post-disposal re-entry** | No terminal `Disposed` gate on operations | `ObjectDisposedException` thrown on `ConnectAsync`, `DisconnectAsync`, `StartRecordingAsync`, `StopRecordingAsync`, `AttachUi`; `DisposeAsync` and `ShutdownAsync` are idempotent | `DisposeAsyncIsIdempotentAndRejectsPostDisposalOperations` |
| **Lock-reentrancy deadlock on cancel or UI callback** | Cancelling or invoking UI events inside lock | `_activeOperationCts.Cancel()`, `SnapshotChanged`, and `ObservationReceived` always execute outside `lock (_gate)` | Code inspection + concurrent tests |

---

## 2. Residual Scope & Limitations

1. **Wave 2 WPF Integration:** `AcquisitionMonitor.xaml.cs` and `MainWindow.xaml.cs` still contain the pre-Wave-2 fields until Wave 2 wires `AcquisitionLifecycleController` into the window and view.
2. **Non-Cooperative `ElmAcquisitionSessionRunner` Transport:** `ElmAcquisitionSession.ConnectAsync` and `ExecuteApprovedCommandAsync` hold `_transportLock` across `WriteAndReadRawLockedAsync`; a permanently blocked transport in `Recording` cannot release `_transportLock` until its `commandTimeout` or cancellation completes. `ShutdownAsync` handles this safely by not awaiting `_runner.DisposeAsync()` synchronously past `shutdownTimeout` and instead deferring disposal until the worker terminates.
3. **`Draining` / `Finalizing` Granularity in `ElmAcquisitionSessionRunner`:** `RecordingCoordinator.RecordAsync` encapsulates `ingress.CompleteWriter()`, writer drain, and `writer.FinalizeAsync` internally without external phase callbacks, so `ElmAcquisitionSessionRunner` reports `Starting` and `Recording` while `AcquisitionLifecycleController` reports `Stopping` upon stop/shutdown cancellation and transitions to `Completed` or `Faulted` once `RecordAsync` completes.
