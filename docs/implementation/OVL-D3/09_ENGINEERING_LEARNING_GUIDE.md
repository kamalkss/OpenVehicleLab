# OVL-D3 — Engineering Learning Guide

This guide explains the concurrency, lifecycle, and UI-separation principles behind `OVL-D3` (Wave 1) using the exact classes and failure modes in `OpenVehicleLab.Desktop.Lifecycle`.

---

## 1. Separating Ownership from Presentation in Tabbed Desktop UIs

A classic desktop bug (`F-D3`) occurs when a transient visual `UserControl` (`AcquisitionMonitor`) owns long-lived OS/storage resources (`ElmAcquisitionSession`, SQLite writer tasks, `CancellationTokenSource`) and ties cleanup to `FrameworkElement.Unloaded`:

1. In WPF `TabControl`, switching from `MonitorTab` to `FaultTab` detaches `AcquisitionMonitor` from the visual tree and raises `Unloaded`!
2. Disposing the session inside `Unloaded` destroys an active recording simply because the engineer inspected a DTC or chart on another tab.
3. Conversely, synchronous `Dispose()` inside `Window.Closed` cannot await asynchronous SQLite draining and finalization without risking UI deadlocks (`DispatcherSynchronizationContext`) or leaving unfinalized SQLite sessions behind.

**Solution:** Move ownership to a **window-owned** `AcquisitionLifecycleController` (`MainWindow` in Wave 2), while `AcquisitionMonitor` becomes a replaceable/detachable view via `AttachUi()` and `DetachUi()`.

---

## 2. Three Orthogonal State Machines (Never Collapse Them)

Why does `AcquisitionLifecycleState` have 10 states while `ElmAcquisitionState` has 6 and `RuntimeSessionState` has 5?

- **Adapter transport (`ElmAcquisitionState`):** Models the physical/scripted ELM/STN wire state (`Disconnected`, `Connecting`, `Ready`, `Recording`, `Stopping`, `Faulted`).
- **SQLite session (`RuntimeSessionState`):** Models the persisted transaction log (`Created`, `Recording`, `Draining`, `Finalized`, `Faulted`).
- **Desktop controller (`AcquisitionLifecycleState`):** Models the **orchestration window** (`Idle`, `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed`).

Separating them eliminates contradictory states: for instance, `ElmAcquisitionSession` returns to `Ready` as soon as `ElmObservationSource.DisposeAsync()` runs, **before** `RecordingCoordinator` finishes draining buffered ingress batches and calling `writer.FinalizeAsync`. Modeling `Draining` and `Finalizing` explicitly in the controller prevents the UI from prematurely unlocking new recordings or exiting while SQLite finalization is still running.

---

## 3. Lock Discipline: Never Cancel or Invoke Callbacks Inside a Lock

In `AcquisitionLifecycleController`:
- `_gate` protects only fast in-memory state transitions, generation counters, and bounded observation buffers.
- `CancellationTokenSource.Cancel()` is **always** called outside `lock (_gate)`. Why? Because `CancellationToken.Register` callbacks execute synchronously on the cancelling thread unless scheduled elsewhere; if a registered callback touches controller state, cancelling inside `_gate` risks lock-order inversion or reentrancy bugs.
- `SnapshotChanged` and `ObservationReceived` are **always** invoked outside `lock (_gate)` using an immutable `AcquisitionLifecycleSnapshot` captured under `_gate`.

---

## 4. Monotonic Generation Tokens & Bounded View Buffers

Suppose Run 1 stalls or completes, and Run 2 begins immediately. A delayed callback from Run 1's background thread (`onObservation` or `onPhaseChanged`) could arrive after Run 1 ended—or even while Run 2 is active.

- Every `ConnectAsync` and `StartRecordingAsync` increments `_generation` monotonically.
- Callbacks capture `long generation` at run start and check **both** `generation == _generation` **and** that `_state` is still in an active phase (`Starting..Finalizing`) before mutating state or emitting events.
- While `IsUiAttached == false`, observations are still counted and stored in a strictly bounded per-operation queue (`MaxBufferedObservationsPerOperation = 120`), so `AttachUi()` resynchronizes the view immediately without unbounded memory growth or missed samples.

---

## 5. Bounded Non-Blocking Shutdown & Late-Fault Observation

When a user closes the application during `Recording` or `Finalizing`:
1. `ShutdownAsync(TimeSpan shutdownTimeout)` cancels `_activeOperationCts`, detaches UI events immediately, and waits via `Task.WhenAny(activeWorker, Task.Delay(Timeout.Infinite, budgetCts.Token))`.
2. **Cooperative path:** The worker drains and finalizes within budget, `ShutdownAsync` awaits `_runner.DisposeAsync()`, transitions to `Disposed`, and returns `CompletedWithinBudget = true, FinalizationConfirmed = true, RequiresRecoveryInspection = false`.
3. **Non-cooperative path:** If a worker ignores cancellation and exceeds `shutdownTimeout`, `ShutdownAsync` **does not** call `_runner.DisposeAsync()` synchronously (which would hang on `ElmAcquisitionSession._transportLock`!). Instead, `AttachDeferredCleanup(activeWorker)` chains a `ContinueWith` that observes `t.Exception`, disposes `_runner` only after the worker eventually exits, and attaches `.Unwrap().ContinueWith(static t => _ = t.Exception, ..., TaskContinuationOptions.OnlyOnFaulted)` so no `UnobservedTaskException` ever escapes. `ShutdownAsync` returns immediately with `CompletedWithinBudget = false, FinalizationConfirmed = false, RequiresRecoveryInspection = true`.
