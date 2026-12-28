# OVL-D3 — Performance & Resource Bounds Notes (Wave 1)

- **Task ID:** `OVL-D3` (Wave 1)

---

## 1. Bounded Memory & Non-Blocking Design

No runtime throughput microbenchmark was required for Wave 1 (pure lifecycle orchestration without SQLite schema or parser changes). Resource bounds enforced by construction:

1. **Strictly Bounded UI Resync Buffer:**
   - `_recentObservationsByOp` retains at most `MaxBufferedObservationsPerOperation` (`120`) `ElmAcquisitionObservation` entries per `OperationId` via FIFO eviction (`Queue<ElmAcquisitionObservation>`), matching `AcquisitionMonitor.RollingChartPointCap = 120`.
   - `_capturedDtcLabels` is capped at `MaxCapturedDtcLabels` (`256`).
   - Snapshots (`BuildSnapshotLocked`) materialize `ImmutableArray` only on state transitions when `IsUiAttached == true`, or when `GetSnapshot()` / `AttachUi()` is explicitly called—never on every incoming observation when detached.
2. **Non-Blocking Shutdown & Zero Arbitrary Sleeps:**
   - `ShutdownAsync` uses `Task.WhenAny(activeWorker, Task.Delay(Timeout.Infinite, budgetCts.Token))` and cancels `budgetCts` upon exit so timer handles are released immediately.
   - All 15 lifecycle tests in `AcquisitionLifecycleControllerTests.cs` execute deterministically in `4.45 s` total (individual controller unit tests `10 ms`–`70 ms`, except the 1s end-to-end offline SQLite integration test) using `TaskCompletionSource` barriers with zero sleep-based synchronization.
