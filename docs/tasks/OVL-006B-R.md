# OVL-006B-R — Evidence Integrity and Acquisition Reliability Checkpoint

- **Status:** Final acceptance pass on `fix/OVL-006B-R-acquisition-reliability` (PR #20)
- **Base commit:** `410926bc1a8949703cb351a94c118df28749049a` (PR #19 `OVL-006B` merged; main CI `48315788762` green on Ubuntu & Windows)
- **Prerequisite Reconciliation:** PR #19 (`OVL-006B`) merged before the previously proposed `OVL-006-R3` stabilization task was executed. This checkpoint combines inherited `R01`–`R10`, `OVL-006B` `B01`–`B19`, and final acceptance corrections `C01`–`C09`.
- **Non-goals:** No physical hardware, serial ports, ESP32 flashing, CAN, OBD-II, `OVL-006H`, desktop UI, AI/MCP, automatic merge, or physical gate acceptance (`G1`–`G5` remain unpassed).

## Findings Classification Ledger

Categories: **Resolved and verified** | **Implemented, verification incomplete** | **Restricted by explicit contract** | **Deferred residual risk** | **Blocked**

### Inherited R01–R10
- **R01 (Ambiguous commit acknowledgement):** **Resolved and verified** — `RecordingCoordinator` validates full `CommitReceipt` (`C02`), flags `HasAmbiguousCommit = true` + `UnknownTail`, never auto-retries, and reconciles via `ISessionInspector` (`ReconciledFromStore`) or explicitly reports `Unreconciled`.
- **R02 (Operation outcome vs confirmed persisted state):** **Resolved and verified** — `RecordingResult` carries `FinalizationConfirmed` (default `false`), `ConfirmedPersistedState`, `HasAmbiguousCommit`, and `RecordingProgressConfidence`.
- **R03 (Recording shutdown & cleanup deadlines):** **Restricted by explicit contract** — bounded cooperative cleanup deadlines enforced; synchronous native SQLite I/O cannot be forcibly preempted without unsafe thread termination, and exclusive writer lock is retained until worker exit.
- **R04 (Writer state transitions):** **Resolved and verified** — `DedicatedSqliteSessionWriter` rejects `Complete` from `Created`, duplicate terminal transitions, and appends outside `Recording`.
- **R05 (Writer metadata validation):** **Resolved and verified** — validates `EvidenceLimits.MaxCompletenessReasons`, UTF-8 byte lengths (`<= MaxIdentifierBytes`), duplicate/empty reasons, and `SessionFinalization` immutability (`C07`).
- **R06 (Snapshot reader single-use & bounds):** **Resolved and verified** — `SqliteCommittedEvidenceReader.ReadRecordsAsync` acquires single-use guard inside the async iterator body with linked cancellation tokens, caps `batchSize`, and uses dynamic per-page raw-byte pagination (`C06`) without skipping records.
- **R07 (Batch ownership & quota integrity):** **Resolved and verified** — `EvidenceBatch` snapshots inputs into `ImmutableArray` (rejecting null entries); `DedicatedSqliteSessionWriter` checks `Math.Max(authoritativeBytes, EstimatedPayloadBytes)` against logical storage quota (documented as DB+WAL+payload logical estimate, not OS filesystem quota).
- **R08 (Scenario configuration semantics):** **Resolved and verified** — `DeterministicScenarioSource` now rejects custom `ScenarioDefinition` overrides for fixed `QualityAndAbsenceId` and `DisruptionAndResetId` fixtures while preserving all 10 `OVL-CANON-1` catalog golden vectors.
- **R09 (Shared quality & loss rules):** **Resolved and verified** — `SourceFailureKind`/`SourceAcquisitionException` shared by both `RecordingCoordinator` and `InMemoryEvidenceAssembler` (`C03`); `LossAccumulator.AddKnown` prevents aggregate overflow (`C09`) across recorder, inspection, and replay.
- **R10 (Documentation reconciliation):** **Resolved and verified** — status, finite-stream vs USB contract, and individual item ledger reconciled in `WIRE.md` and `OVL-006B-R.md`.

### OVL-006B B01–B19
- **B01 (Missing terminal information):** **Resolved and verified** — persists `UnknownTail` + `SourceFault` + `HasUnknownLoss = true`, verified across 0, 1, 2 observations and reopened SQLite replay.
- **B02 (Device-reported loss):** **Resolved and verified** — yields durable `QualityEvent(QualityKind.QueueOverflow, "device-wire", knownCount: checkedOrNull)` before faulting (plus checks `EmittedObservations` mismatch); verified for `5`, `long.MaxValue`, and `long.MaxValue + 1`.
- **B03 (Early abandonment state):** **Resolved and verified** — `WireSessionState.Abandoned` set deterministically in iterator `finally`.
- **B04 (Post-read lifecycle recheck before EOF):** **Resolved and verified** — `ThrowIfFaultedByLifecycle` runs immediately after `Stream.ReadAsync` before checking `bytesRead == 0`.
- **B05 (Concurrent disposal during blocking read):** **Restricted by explicit contract** — finite-stream `OVL-006B` requires cooperative stream cancellation/termination before concurrent disposal; physical port disconnect/cancel lifetime is tracked for `OVL-006H`.
- **B06 (Finite EOF vs future USB lifetime):** **Resolved and verified** — finite EOF preserved in `OVL-006B`; `OVL-006H` persistent USB capture-boundary prerequisite documented in `WIRE.md`.
- **B07 (Ambiguous commit SQLite verification):** **Resolved and verified** — deterministic observation-batch fault injection verified against fresh `SqliteSessionStore.InspectAsync`.
- **B08 (Snapshot reader memory bounds):** **Resolved and verified** — dynamic per-page raw-byte pagination (`<= DefaultMaxTotalAdmittedBytes`) without skipping records (`C06`).
- **B09 (Cumulative `DeviceStatus` validation):** **Resolved and verified** — validates monotonic `EmittedObservations`, monotonic `QueueHighWatermark`, `Running -> Stopping -> TerminalComplete`, no `Stopping -> Running`, no observations after `Stopping`, and no duplicate terminal.
- **B10 (Protocol completion vs capture completeness):** **Resolved and verified** — tested valid 2-obs stream with `ExpectedObservationCount` 1, 2, 3.
- **B11 (Accurate provenance defaults):** **Resolved and verified** — `WireSessionOptions.Default.Seed = null`, `GeneratorId = "ovl.wire.synthetic-producer"`.
- **B12 (Independent durable canonical oracle):** **Resolved and verified** — committed reproducible fixture `fixtures/synthetic/wire-v1/native_two_obs_canonical.json` independently hashed via Python 3 stdlib `fixtures/synthetic/canonical-v1/reference_oracle.py` (`ovl-evid-1:sha256:1042735209ed65dc13c40d6d41201cda4d11b7592a81e75715fd5f1f7782a398`).
- **B13–B16 (Bounded native process execution & freshness):** **Resolved and verified** — bounded stdout (`65_536 B`), fail-fast cancellation, `Kill(entireProcessTree: true)` with bounded parent-exit confirmation, and source-vs-binary freshness check when `OVL_NATIVE_PRODUCER_PATH` is unset.
- **B17 (Live native-producer backpressure vs pre-materialized bytes):** **Deferred residual risk** — native C++ integration pre-materializes producer output before recording (bounded `WireObservationSource` backpressure is tested via `ChunkedMemoryStream` and tight `RecordingOptions`, not live OS pipe backpressure from the C++ binary).
- **B18 (Parameterized failure matrix):** **Resolved and verified** — 20 `[TestCase]` parameterized cases in `WireSessionFailureMatrixTests`.
- **B19 (Evaluated dependency guard):** **Resolved and verified** — evaluated `dotnet msbuild` verifies `Adapters.Wire` references only `Core` and `Protocol` with zero NuGet packages.

### Final Acceptance Corrections C01–C09
- **C01:** **Resolved and verified** (`RecordingProgressConfidence` + `FinalizationConfirmed = false` default).
- **C02:** **Resolved and verified** (complete `CommitReceipt` validation including `FirstAppendIndex` and clock-only zero-advance).
- **C03:** **Resolved and verified** (`InMemoryEvidenceAssembler` handles `SourceAcquisitionException` identically to `RecordingCoordinator`).
- **C04/C05:** **Restricted by explicit contract** (cooperative finite-stream disposal & bounded coordinator drain; physical transport cancellation deferred to `OVL-006H`).
- **C06:** **Resolved and verified** (dynamic per-page raw-byte pagination in `SqliteCommittedEvidenceReader`).
- **C07/C08:** **Resolved and verified** (`SessionFinalization` & `EvidenceBatch` immutability + authoritative quota bounds).
- **C09:** **Resolved and verified** (`LossAccumulator.AddKnown` overflow-safe aggregation across recorder, inspection, and replay).
