# SB10 Load, Burst, and Soak Validation Report

**Task:** SB10 · Prove end-to-end behaviour under load  
**Branch:** `task/sb10-load-burst-soak-validation` (stacked on `4089c97`)  
**Scope:** Offline synthetic validation only (deterministic duplex pipe + independent `CanSequenceLedger` + real `SqliteSessionStore` + WPF `PassiveCanMonitorController` on STA `Dispatcher`). No physical serial ports, no hardware, no firmware changes.

## Reference PC Hardware Summary

- **OS:** Microsoft Windows NT 10.0.26300.0 (Windows 11 x64)
- **Logical CPUs:** 8
- **Available RAM:** 23.8 GiB (`GC.GetGCMemoryInfo().TotalAvailableMemoryBytes`)
- **Runtime / Config:** .NET 10.0 (`net10.0` / `net10.0-windows`), `Debug` configuration, sequential execution (`-m:1`, `--no-build`)

## Test Suites Added

1. `tests/OpenVehicleLab.Adapters.Wire.Tests/PassiveCanLoadAndSoakTests.cs`
   - `Nominal12000FramesZeroLossReconcilesEveryRowOnSqliteReopen` (12,000 frames representing 60 s @ 200 fps device ticks, unthrottled deterministic run)
   - `Burst4000FramesAt2000FpsZeroLossReconcilesEveryRowOnSqliteReopen` (4,000 frames, real-time 2 s @ 2,000 fps)
   - `SlowSqliteSinkBoundedStopAndOverloadAccountingReconcilesPrefix` (15 ms/batch artificial SQLite delay, bounded 64-entry device ring, bounded 16 KiB pipe pause threshold)
   - `ForcedDisconnectMidCapturePreservesCommittedPrefixAndMarksUnknownTail` (simulated `IOException` mid-stream at 600 frames)
   - `BoundedDiskQuotaStopsCaptureTruthfullyAndPreservesCommittedPrefix` (`LogicalStorageQuotaBytes = 262,144` bytes)
   - `[Explicit]` `ExplicitRealTimeNominal60sAt200FpsBenchmark` (real-time 60 s @ 200 fps)
   - `[Explicit]` `ExplicitOneHourSyntheticSoakWithBoundedDiskQuota` (real-time 1 h @ 200 fps, 720,000 frames, 64 MiB quota)

2. `tests/OpenVehicleLab.Desktop.Tests/Can/PassiveCanMonitorLoadTests.cs`
   - `Nominal12000FramesMonitorDispatchLagStopLatencyAndSqliteReconcile` (12,000 frames across 600 unique CAN IDs exercising the 512-key cap and 500-row ring buffer, real STA WPF `Dispatcher`)
   - `Burst4000FramesAt2000FpsMonitorPreservesZeroLossAndResponsiveStop` (4,000 frames, real-time 2 s @ 2,000 fps, real STA WPF `Dispatcher`)
   - `SlowSqliteSinkAndForcedDisconnectInMonitorMarksLossOrUnknownTailAndStopsCleanly` (slow SQLite sink + forced disconnect in `PassiveCanMonitorController`)

## Observed Measurements (3 Repeats)

### 1. Wire + SQLite Pipeline (`PassiveCanCaptureWorkflow` + `SqliteSessionStore`)

| Scenario | Repeat | Frames (Committed / Dropped) | Peak Ring Watermark | Stop / Elapsed Latency (target `< 3,000 ms`) | Commit p50 (ms) | Commit p95 (ms) | Commit p99 (ms) | Commit Max (ms) | Process CPU (ms / %) | Managed Mem Delta (MiB) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Nominal 12k (60s @ 200 fps ticks) | 1 | 12,000 / 0 | 64 | 134.23 ms | 7.95 | 11.04 | 12.46 | 12.67 | 640.6 ms / 17.66% | 0.98 |
| Nominal 12k (60s @ 200 fps ticks) | 2 | 12,000 / 0 | 64 | 142.73 ms | 8.30 | 12.18 | 13.47 | 14.05 | 890.6 ms / 23.14% | 0.98 |
| Nominal 12k (60s @ 200 fps ticks) | 3 | 12,000 / 0 | 64 | 127.16 ms | 8.31 | 11.73 | 14.62 | 15.50 | 687.5 ms / 18.43% | 0.98 |
| Burst 4k (real-time 2s @ 2,000 fps) | 1 | 4,000 / 0 | 16 | 21.53 ms | 3.08 | 4.78 | 5.81 | 8.48 | 1,343.8 ms / 8.20% | 0.33 |
| Burst 4k (real-time 2s @ 2,000 fps) | 2 | 4,000 / 0 | 16 | 21.35 ms | 3.02 | 4.39 | 5.17 | 19.50 | 1,187.5 ms / 7.27% | 0.28 |
| Burst 4k (real-time 2s @ 2,000 fps) | 3 | 4,000 / 0 | 16 | 24.08 ms | 2.93 | 4.21 | 5.16 | 6.97 | 1,406.2 ms / 8.61% | 0.33 |
| Slow SQLite Sink (15 ms/batch) | 1 | 512 / 160 | 64 | 911.09 ms | — | — | — | — | — | — |
| Slow SQLite Sink (15 ms/batch) | 2 | 512 / 144 | 64 | 909.20 ms | — | — | — | — | — | — |
| Slow SQLite Sink (15 ms/batch) | 3 | 512 / 192 | 64 | 903.52 ms | — | — | — | — | — | — |
| Forced Disconnect (600 frames) | 1 | 390 / unknown tail | — | 66.80 ms | — | — | — | — | — | — |
| Forced Disconnect (600 frames) | 2 | 390 / unknown tail | — | 67.91 ms | — | — | — | — | — | — |
| Forced Disconnect (600 frames) | 3 | 387 / unknown tail | — | 67.03 ms | — | — | — | — | — | — |
| Disk Quota (256 KiB logical) | 1 | 448 / quota stop | — | 323.18 ms | — | — | — | — | — | — |
| Disk Quota (256 KiB logical) | 2 | 448 / quota stop | — | 397.20 ms | — | — | — | — | — | — |
| Disk Quota (256 KiB logical) | 3 | 448 / quota stop | — | 393.08 ms | — | — | — | — | — | — |

### 2. WPF Monitor Controller (`PassiveCanMonitorController` + STA `Dispatcher`)

| Scenario | Repeat | Frames (Committed / Dropped) | Peak Ring / UI Cap | UI Snapshots | UI Dispatch p50 (ms) | UI Dispatch p95 (ms, `< 150 ms`) | UI Dispatch p99 (ms) | UI Dispatch Max (ms) | Stop / Elapsed (ms, `< 3,000 ms`) | Commit p95 (ms) | Process CPU (ms / %) | Managed Mem Delta (MiB) |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Nominal 12k (600 IDs) | 1 | 12,000 / 0 | 64 / 512 keys | 12,070 | 0.28 | 18.14 | 20.46 | 20.68 | 198.65 | 34.84 | 1,515.6 ms / 20.01% | 40.73 |
| Nominal 12k (600 IDs) | 2 | 12,000 / 0 | 64 / 512 keys | 12,067 | 0.36 | 7.40 | 10.89 | 17.58 | 161.17 | 25.94 | 1,578.1 ms / 22.99% | 40.65 |
| Nominal 12k (600 IDs) | 3 | 12,000 / 0 | 64 / 512 keys | 12,065 | 0.11 | 12.68 | 14.74 | 19.10 | 154.47 | 30.15 | 1,515.6 ms / 20.21% | 40.21 |
| Burst 4k (2s @ 2,000 fps) | 1 | 4,000 / 0 | 16 / 32 keys | 4,283 | 0.05 | 0.15 | 3.44 | 5.52 | 38.26 | 6.00 | 1,734.4 ms / 9.27% | 18.63 |
| Burst 4k (2s @ 2,000 fps) | 2 | 4,000 / 0 | 16 / 32 keys | 4,289 | 0.05 | 0.15 | 0.23 | 14.12 | 39.70 | 6.31 | 1,828.1 ms / 9.95% | 18.71 |
| Burst 4k (2s @ 2,000 fps) | 3 | 4,000 / 0 | 16 / 32 keys | 4,236 | 0.05 | 0.16 | 0.49 | 8.18 | 513.65 | 9.30 | 1,843.8 ms / 8.18% | 18.45 |
| Slow SQLite Sink (15 ms/batch) | 1 | 512 / 160 | 64 | — | — | — | — | — | 906.93 | — | — | — |
| Slow SQLite Sink (15 ms/batch) | 2 | 512 / 160 | 64 | — | — | — | — | — | 889.03 | — | — | — |
| Slow SQLite Sink (15 ms/batch) | 3 | 512 / 240 | 64 | — | — | — | — | — | 908.98 | — | — | — |
| Forced Disconnect (500 frames) | 1 | 128 / unknown tail | — | — | — | — | — | — | 63.57 | — | — | — |
| Forced Disconnect (500 frames) | 2 | 128 / unknown tail | — | — | — | — | — | — | 61.79 | — | — | — |
| Forced Disconnect (500 frames) | 3 | 128 / unknown tail | — | — | — | — | — | — | 106.94 | — | — | — |

## Findings and Bottleneck Observations

1. **Zero-loss & Reconciliation:** All nominal (12,000 frames) and burst (4,000 frames @ 2,000 fps) runs achieved 0 loss and 1:1 SQLite reopen reconciliation against `CanSequenceLedger`, including `AssembledEvidenceSession` header/completeness consistency (`CompletenessStatus.Complete`, `OperationalOutcome.StoppedNormally`, `Provenance.Origin == EvidenceOrigin.Physical`, `ClockSegments.Length >= 1`).
2. **Stop & UI Dispatch Targets:** Stop latency was consistently `< 520 ms` on all nominal/burst runs and `~889–911 ms` under a 15 ms/batch slow SQLite sink (well below the `3 s` target). UI `Dispatcher.InvokeAsync` dispatch lag p95 was `0.15–18.14 ms` (well below the `150 ms` target).
3. **Observation on `SnapshotChanged` Frequency:** During the 12,000-frame unthrottled run, `PassiveCanMonitorController` emitted ~12,065 `SnapshotChanged` events because `OnWorkflowSnapshot` fires on every provisional observation increment in addition to the 100 ms coalesced `FlushPendingProvisional` path. Even at that rate, `Dispatcher` dispatch lag stayed under `21 ms` max; however, if future UI bindings do heavier per-snapshot work, coalescing `OnWorkflowSnapshot` alongside `FlushPendingProvisional` would further reduce UI snapshot churn.
4. **Unrun `[Explicit]` Tests:** `ExplicitRealTimeNominal60sAt200FpsBenchmark` (60 s) and `ExplicitOneHourSyntheticSoakWithBoundedDiskQuota` (1 h) are implemented and marked `[Explicit]` so they are skipped in default CI runs and available for manual soak execution.
