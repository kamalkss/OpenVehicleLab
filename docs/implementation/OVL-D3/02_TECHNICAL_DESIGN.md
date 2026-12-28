# OVL-D3 — Technical Design: Window-Owned Acquisition Lifecycle Foundation

- **Task ID:** `OVL-D3` (Wave 1)
- **Target Assembly:** `OpenVehicleLab.Desktop` (`OpenVehicleLab.Desktop.Lifecycle`)

---

## 1. Architectural Separation & Orthogonal State Mapping

A key source of fragility in `F-D3` is conflating three distinct lifecycles:
1. **Adapter Transport Lifecycle (`ElmAcquisitionState` in `Core`):** `Disconnected`, `Connecting`, `Ready`, `Recording`, `Stopping`, `Faulted`.
2. **Persistence Session Lifecycle (`RuntimeSessionState` in `Core` / SQLite):** `Created`, `Recording`, `Draining`, `Finalized`, `Faulted`.
3. **Window-Owned Desktop Orchestration Lifecycle (`AcquisitionLifecycleState`):** `Idle`, `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed`.

| `AcquisitionLifecycleState` | `ElmAcquisitionState` | `RecordingCoordinator` / `RuntimeSessionState` | Allowed Next States |
|---|---|---|---|
| `Idle` | `Disconnected` or `Ready` | None active | `Connecting`, `Starting`, `Disposed` |
| `Connecting` | `Connecting` | None | `Idle`, `Faulted`, `Disposed` |
| `Starting` | `Ready` -> `Recording` | `Created` -> `MarkRecordingAsync` | `Recording`, `Stopping`, `Completed`, `Faulted`, `Disposed` |
| `Recording` | `Recording` | `Recording` (ingress + writer active) | `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed` |
| `Stopping` | `Recording` / `Stopping` boundary | Intake cancellation signalled | `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed` |
| `Draining` | `Ready` (source disposed) | `Draining` (`ingress.CompleteWriter` + bounded writer flush) | `Finalizing`, `Completed`, `Faulted`, `Disposed` |
| `Finalizing` | `Ready` | `writer.FinalizeAsync` + optional `ISessionInspector` reconciliation | `Completed`, `Faulted`, `Disposed` |
| `Completed` | `Ready` (or `Disconnected` on disconnect) | `Finalized` (`FinalizationConfirmed == true` or clean pre-session cancel) | `Starting`, `Idle` (via `DisconnectAsync`), `Disposed` |
| `Faulted` | `Faulted` / `Ready` / `Disconnected` | `Faulted` or unconfirmed finalization | `Connecting`, `Starting`, `Idle` (via `DisconnectAsync`), `Disposed` |
| `Disposed` | Disposed | Terminal (any late non-cooperative worker observed & deferred-disposed) | Terminal |

---

## 2. Component Diagram

```mermaid
flowchart TB
    subgraph Window["MainWindow (Wave 2 Owner)"]
        CTRL["AcquisitionLifecycleController\n(10-state FSM, _gate lock,\n_generation, _activeOperationCts,\n_activeWorkerTask, _inFlightStopTask,\n_shutdownTask, bounded UI buffer)"]
    end

    subgraph View["AcquisitionMonitor (Wave 2 View)"]
        UI["AttachUi() / DetachUi()\nSnapshotChanged / ObservationReceived"]
    end

    subgraph Seam["Session Execution Seam"]
        IFACE["IAcquisitionSessionRunner"]
        ELM["ElmAcquisitionSessionRunner"]
        SESSION["ElmAcquisitionSession (Core)"]
        COORD["RecordingCoordinator.RecordAsync (Core)"]
        STORE["SqliteSessionStore (Storage.Sqlite)"]
    end

    UI <--> CTRL
    CTRL --> IFACE
    ELM -.implements.-> IFACE
    ELM --> SESSION
    ELM --> COORD
    ELM --> STORE
```

---

## 3. Synchronization, Cancellation, and Shutdown Mechanics

1. **Lock Discipline (`_gate`):**
   - All state reads/writes, generation checks, CTS/worker references, UI attachment flag, and bounded observation queues are serialized under `_gate`.
   - `_activeOperationCts.Cancel()` and UI events (`SnapshotChanged`, `ObservationReceived`) are **never** invoked while holding `_gate`, eliminating lock-order inversion and synchronous cancellation callback deadlocks.
2. **Generation & Active-Phase Guards:**
   - `_generation` increments monotonically on every `ConnectAsync` and `StartRecordingAsync`.
   - `HandleRunnerPhaseChanged` accepts runner phase transitions only when `generation == _generation`, `_state != Disposed`, and `_state` is an active recording phase (`Starting..Finalizing`), permitting monotonic forward transitions only.
   - `HandleRunnerObservation` accepts observations only when `generation == _generation` and `_state` is `Starting..Draining`, buffering them internally even when `_isUiAttached == false`, and invoking `ObservationReceived` only when `_isUiAttached == true`.
3. **Non-Cooperative Shutdown & Late-Fault Observation:**
   - When `activeWorker` does not finish within `shutdownTimeout`, `ExecuteShutdownAsync` avoids awaiting `_runner.DisposeAsync()` synchronously (since `ElmAcquisitionSession.DisposeAsync()` acquires `_transportLock`, which a blocked worker could hold).
   - Instead, `AttachDeferredCleanup(activeWorker)` attaches a continuation that observes `t.Exception`, awaits `_runner.DisposeAsync()` once the worker eventually terminates, and chains `.Unwrap().ContinueWith(static t => _ = t.Exception, ..., TaskContinuationOptions.OnlyOnFaulted)` so no `UnobservedTaskException` can ever escape.
   - Each worker's `finally` block owns `opCts.Dispose()`, ensuring `CancellationTokenSource` is never disposed while a worker is still observing `opCts.Token`.
