# OVL-D3 — Engineering Specification: Window-Owned Acquisition Lifecycle Foundation

- **Task ID:** `OVL-D3` (Wave 1)
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [SAFETY.md](../../SAFETY.md) · [CODE_STYLE.md](../../engineering/CODE_STYLE.md)

---

## 1. Functional Requirements

- **FR-1 (10-State Lifecycle Machine):** `AcquisitionLifecycleController` MUST model the exact 10 states in `AcquisitionLifecycleState`: `Idle`, `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, `Finalizing`, `Completed`, `Faulted`, `Disposed`.
- **FR-2 (Orthogonal State Mapping):** The specification and XML docs MUST map `AcquisitionLifecycleState` cleanly onto `ElmAcquisitionState` (`Disconnected`, `Connecting`, `Ready`, `Recording`, `Stopping`, `Faulted`) and `RecordingCoordinator` (`RuntimeSessionState`: `Created`, `Recording`, `Draining`, `Finalized`, `Faulted`) without contradicting adapter or SQLite persistence semantics.
- **FR-3 (Single-Owner Concurrency & Overlapping Request Prevention):**
  - Only one `ConnectAsync`, `StartRecordingAsync`, or `DisconnectAsync` operation may be active at a time.
  - Overlapping `ConnectAsync` or `StartRecordingAsync` calls while in `Connecting`, `Starting`, `Recording`, `Stopping`, `Draining`, or `Finalizing` MUST fail with `InvalidOperationException`.
  - Calling `ConnectAsync` while already connected MUST fail with `InvalidOperationException`.
  - Calling `StartRecordingAsync` while disconnected MUST fail with `InvalidOperationException`.
- **FR-4 (Idempotent Stop):** Calling `StopRecordingAsync()` concurrently or repeatedly while in `Starting`, `Recording`, `Stopping`, `Draining`, or `Finalizing` MUST return/await the same in-flight stop completion task and signal cancellation at most once. Calling `StopRecordingAsync()` when `Idle`, `Completed`, or `Faulted` MUST return the last result without error.
- **FR-5 (Tab Attach / Detach Separation):**
  - `DetachUi()` MUST set `IsUiAttached = false` and suppress `ObservationReceived` and `SnapshotChanged` emissions, while NEVER stopping or cancelling an active recording.
  - While detached, the controller MUST continue updating internal state, observation counts, DTC labels, and bounded per-channel observation buffers (capped at `MaxBufferedObservationsPerOperation = 120` per operation and `MaxCapturedDtcLabels = 256`).
  - `AttachUi()` MUST set `IsUiAttached = true` and return an `AcquisitionLifecycleSnapshot` reflecting current state and buffered progress so a re-attached tab resynchronizes cleanly.
- **FR-6 (Generation & Disposal Guards):** Each `ConnectAsync` and `StartRecordingAsync` increments a monotonic `Generation` counter. Callbacks (`onPhaseChanged`, `onObservation`) or worker completions from a superseded generation, completed run, or disposed controller MUST be ignored and MUST NEVER mutate current run state or emit UI events.
- **FR-7 (Bounded Non-Blocking Asynchronous Shutdown):**
  - `ShutdownAsync(TimeSpan shutdownTimeout, CancellationToken cancellationToken = default)` MUST cancel any active `CancellationTokenSource`, detach UI notifications immediately, await the active worker up to `shutdownTimeout`, and dispose the runner when the worker exits within budget.
  - If a non-cooperative worker exceeds `shutdownTimeout` (or caller cancels `cancellationToken`), `ShutdownAsync` MUST return promptly with `AcquisitionShutdownOutcome`:
    - `CompletedWithinBudget = false`
    - `FinalizationConfirmed = false`
    - `RequiresRecoveryInspection = true`
    - `FinalState = AcquisitionLifecycleState.Disposed`
    and attach late-fault observation + deferred runner disposal so no `TaskScheduler.UnobservedTaskException` escapes.
  - `ShutdownAsync` and `DisposeAsync` MUST be idempotent.
- **FR-8 (Post-Disposal Rejection):** After `Disposed`, `ConnectAsync`, `DisconnectAsync`, `StartRecordingAsync`, `StopRecordingAsync`, and `AttachUi` MUST throw `ObjectDisposedException`. `DetachUi` remains a safe no-op during closing view teardown.

---

## 2. Non-Functional Requirements

- **NFR-1 (Offline Safety Gate G0):** `ElmAcquisitionSessionRunner` MUST default exclusively to offline synthetic/scripted transports (`SyntheticElmTranscriptScenario`) and local `SqliteSessionStore` workspaces; zero physical serial/CAN access.
- **NFR-2 (Core Purity):** Zero changes to `OpenVehicleLab.Core`; `CoreDependencyGuardTests` remains untouched and green.
- **NFR-3 (Deterministic Testing):** All concurrency and lifecycle tests in `AcquisitionLifecycleControllerTests.cs` MUST synchronize via `TaskCompletionSource` / `CancellationTokenRegistration` / deterministic signals with zero sleep-based timing races.
- **NFR-4 (Code Style & Analyzer Hygiene):** Strictly one primary type per file, namespace matching folder (`OpenVehicleLab.Desktop.Lifecycle`), zero warnings under `TreatWarningsAsErrors=true` and `AnalysisLevel=latest-recommended`.
