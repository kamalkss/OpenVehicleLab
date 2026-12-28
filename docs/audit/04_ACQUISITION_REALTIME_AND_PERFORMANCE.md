# 04 · Acquisition, Real-Time Behaviour, and Performance

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Paths use `C = src/OpenVehicleLab.Core/`, `W = src/OpenVehicleLab.Adapters.Wire/`, `S = src/OpenVehicleLab.Storage.Sqlite/`, `CLI = src/OpenVehicleLab.Cli/`, `D = src/OpenVehicleLab.Desktop/`, `ST = tests/OpenVehicleLab.Storage.Tests/`. Compare [EVIDENCE.md](../contracts/EVIDENCE.md) §§4–8, [OVL-S1 Performance Report](../implementation/OVL-S1/07_PERFORMANCE_REPORT.md), and [06 · Desktop and user experience](06_DESKTOP_AND_USER_EXPERIENCE.md).

## Bounded recording and acquisition scheduling

```mermaid
flowchart LR
    SRC["IObservationSource (1-at-a-time pull)"] -->|"ValidateAndAdmit"| ING["BoundedEvidenceIngress (2048 items / 8 MiB)"]
    ING -->|"Batch <=256 / <=1 MiB / 100 ms"| WR["DedicatedSqliteSessionWriter (8-op queue + 1 OS thread)"]
    WR -->|"Single Tx: segments + records + commit_cursor"| DB["SQLite (WAL + synchronous=FULL)"]
    WR -.->|"FaultConsumer + intakeCts.Cancel"| SRC
```

* **Ingress backpressure & byte accounting (`C/Recording/BoundedEvidenceIngress.cs:11-208`, `RecordingOptions.cs:8-87`):**
  * Defaults: `QueueCapacity = 2,048` items, `MaxQueuedAndInFlightBytes = 8 MiB`, `MaxIndividualPayloadBytes = 64 KiB`, `MetadataOverheadBytes = 128 B`, `BatchRecordLimit = 256`, `BatchByteLimit = 1 MiB`, `MaxBatchAge = 100 ms`, `CleanupDeadline = 10 s`, `LogicalStorageQuotaBytes = 256 MiB`.
  * `BoundedEvidenceIngress` reserves bytes **before** writing to the bounded channel (`lines 59-68`) and holds those reserved bytes until `FlushAsync` finishes (`RecordingCoordinator.cs:169-178`), so items queued in-channel AND batched in-flight against SQLite both count toward the `8 MiB` budget.
  * Writer faults call `ingress.FaultConsumer(ex)` and `intakeCts.Cancel()` (`RecordingCoordinator.cs:252-256`), waking blocked byte waiters and preventing producer deadlock.
* **Batch flush & drain (`C/Recording/RecordingCoordinator.cs:183-249, 419-515`):**
  * Consumer flushes on `BatchRecordLimit`, `BatchByteLimit`, `MaxBatchAge`, or whenever `ingress.Reader.TryRead` drains the currently available channel items (`lines 236-242`), avoiding stalls on sparse sources at the cost of 1 SQLite `FULL` transaction per sparse burst.
  * Drain waits up to `CleanupDeadline` (`10 s`). If the writer outlives `CleanupDeadline`, `RecordingCoordinator` skips `FinalizeAsync`, marks `ProgressConfidence = Unreconciled`, attaches a fault observer (`lines 438-443`), and leaves `SessionLock` owned by the worker until exit (`DedicatedSqliteSessionWriter.cs:164-248`), with `DisposeAsync` throwing `TimeoutException` after its `5 s` join timeout (`lines 171-179`).
* **ELM/STN acquisition scheduling (`C/Diagnostics/ElmAcquisitionSession.cs:10-289`, `ElmObservationSource.cs:15-347`):**
  * Single-owner `_transportLock = new SemaphoreSlim(1, 1)` serializes connect/init/command/disconnect (`_commandTimeout` default `2 s`).
  * `ElmObservationSource` is bounded (`maxCycles` in `[1, 500]`), runs stored/pending/permanent DTC queries (`lines 128-145`) followed by sequential polled PIDs (`lines 147-166`) with `Task.Delay(_pollInterval, ct)` between cycles.
* **USB wire acquisition scheduling (`W/WireObservationSource.cs:15-217`, `CLI/Commands/UsbSyntheticAcquisitionWorkflow.cs:9-209`):**
  * Fixed `ReadBufferBytes` (`256 B` in USB workflow, `4,096 B` default) sliced at `0x00` delimiters (`WireObservationSource.cs:154-194`) so at most 1 decoded frame is retained before yielding into backpressure.
  * `ReadSignalingStream` + `IdempotentTransportCloser` coordinate read-before-trigger ordering and single-shot `SerialPort.Dispose()` unblock on cancellation (`AcquireCommand.cs:108-135`).

## Measured performance & residual scaling observations

* **Inspection latency (`OVL-S1` at `ea73ebd`, `ST/InspectionThroughputBenchmarkTests.cs`):**
  * Baseline `418c8d2` trusted stored `completeness` (`InspectAsync` took `5.292 ms` at 15 rows, `14.933 ms` at 25,000 rows).
  * `OVL-S1` (`SqliteSessionIntegrityValidator.cs:342-603`) uses a covering-index `GROUP BY segment_id` scan over `ix_records_segment_ticks(segment_id, ticks)` plus an unjoined `[1..commit_cursor]` aggregate scan and `QualityEvent` validation loop: `5.287 ms` P50 (15 rows), `9.741 ms` P50 (5,000 rows, 0 quality), `10.916 ms` P50 (5,000 rows, 100 quality, ~43 KB alloc), `29.681 ms` P50 (25,000 rows, ~17 KB alloc, warm OS cache; [07_PERFORMANCE_REPORT.md](../implementation/OVL-S1/07_PERFORMANCE_REPORT.md)).
* **Unmeasured workloads:** `RecorderThroughputBenchmarkTests` (`100`, `1,000`, `5,000 obs/s`), cold-cache HDD/USB storage I/O, concurrent multi-session writer contention, and Desktop WPF dispatcher burst/resize timings (`F-D2`/`D4`) were **not** executed in this audit (the 4 `[Explicit]` benchmarks were skipped in the ordinary suite run).
* **Desktop projection & UI allocation path (`C/Diagnostics/SignalChartProjection.cs:44-250`, `D/ReplayMonitor.xaml.cs:129-222`, `D/AcquisitionMonitor.xaml.cs:134,304-355`):**
  * `DiagnosticSessionReplay` bounds imported samples to `DiagnosticReplayWindow` (default `10,000`) and envelopes to `512`. `SignalChartProjection.Build` caps displayed points at `MaxDisplayPoints = 500` (`SignalChartProjection.cs:122-126`).
  * `AcquisitionMonitor` still posts every live `ElmAcquisitionObservation` to the WPF dispatcher via `Dispatcher.BeginInvoke` (`AcquisitionMonitor.xaml.cs:134`) and redraws the full `AcqPlot` canvas (`lines 349-353`).

## Findings

### F-R1 · `ElmObservationSource` stamps responder observations with pre-query monotonic `ticks` and post-reply `observedUtc`, skewing timing under slow ECU replies

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `C/Diagnostics/ElmObservationSource.cs` (`ReadCoreAsync`, `ExecuteAndBuildEventsAsync`, lines `138-155, 169-203, 293-346`), `D/AcquisitionMonitor.xaml.cs:307, 393-405`.
* **Source evidence:**
  * `ElmObservationSource.cs:138` and `153` read `long ticks = sw.ElapsedTicks * 1_000_000L / Math.Max(1L, Stopwatch.Frequency);` **before** calling `ExecuteAndBuildEventsAsync`.
  * `ExecuteAndBuildEventsAsync` (`lines 176-177`) then awaits `_session.ExecuteApprovedCommandAsync` (which writes the command, waits for ECU + `>` prompt up to `_commandTimeout = 2 s`, and records `observedUtc = DateTimeOffset.UtcNow` at completion in `ElmAcquisitionSession.cs:238`).
  * All responders in that exchange receive the pre-query `ticks` (`lines 197, 219, 253, 272`) while the live callback receives post-reply `observedUtc` (`lines 199, 221, 255, 278`).
* **Reproduction procedure:** Inject a `1.5 s` transport delay before `>` on one PID in a `ScriptedElmTransport` test and compare `RawObservationEvent.Timestamp.Ticks` deltas against `ElmAcquisitionObservation.ObservedUtc` deltas.
* **Expected vs Actual behaviour:**
  * *Expected:* Sample timestamps reflect reply reception time (or explicitly document request-dispatch vs response-receipt timing consistently across monotonic `ticks` and `ObservedUtc`).
  * *Actual:* `ticks` records request dispatch time while `ObservedUtc` records reply completion time; if a timeout (`2 s`) occurs, the timeout event carries the pre-query timestamp rather than the timeout instant.
* **Consequences:** Up to `_commandTimeout` (`2 s`) divergence between recorded `ClockTimestamp.Ticks` and `ObservedUtc`, and timeouts/replies appear instantaneous relative to request start rather than reflecting actual reply/timeout latency.
* **Recommendation:** Sample `Stopwatch` on reply receipt inside `ExecuteAndBuildEventsAsync` (just alongside `observedUtc`) or record separate request/response timings cleanly once physical ELM/STN acquisition (`G3`) is designed.
* **Dependencies:** None (pre-`G3` software cleanup).
* **Acceptance criteria:** `ElmObservationSource` `ClockTimestamp.Ticks` reflects actual exchange completion/timeout instant monotonically within segment 1.

### F-R2 · `DedicatedSqliteSessionWriter` checks logical storage quota only against DB + WAL size and omits `ClockSegment`/SQLite page overhead in batch estimate

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `S/DedicatedSqliteSessionWriter.cs` (`AppendBatchCore`, `ComputeAuthoritativePayloadBytes`, `CheckLogicalStorageQuota`, lines `356-357, 556-590`).
* **Source evidence:**
  * `ComputeAuthoritativePayloadBytes` (`lines 556-576`) sums payload/string bytes only for `batch.Records`, omitting `batch.NewClockSegments` strings, SQLite B-tree/index page overhead (`ix_records_segment_ticks`), and fixed row columns.
  * `CheckLogicalStorageQuota` (`lines 578-590`) checks `dbBytes + walBytes + incomingBytes <= _logicalQuotaBytes` (ignoring `-shm` and SQLite page rounding).
* **Reproduction procedure:** Configure a tight `LogicalStorageQuotaBytes` just above `dbBytes + walBytes + payloadBytes` and append many small rows with index/page growth.
* **Expected vs Actual behaviour:**
  * *Expected:* Explicit documentation/margin accounting for B-tree/index overhead or conservative per-record byte estimate.
  * *Actual:* The final batch before crossing quota can push `dbBytes + walBytes` slightly past `LogicalStorageQuotaBytes` until the *next* batch detects it (though the next batch cleanly rejects with `IOException` without corrupting data).
* **Consequences:** Soft rather than hard byte-exact disk quota enforcement (already noted conceptually in `05_EVIDENCE_STORAGE_AND_REPLAY.md:62`); does not cause unbounded growth or silent loss.
* **Recommendation:** Include per-record metadata/index overhead (`MetadataOverheadBytes`) in `CheckLogicalStorageQuota` and document it as an application logical bound rather than an OS filesystem reservation.
* **Dependencies:** None.
* **Acceptance criteria:** Quota check accounts for per-record and clock-segment overhead; existing `SqliteTransactionAndSchemaTests` quota tests pass.
