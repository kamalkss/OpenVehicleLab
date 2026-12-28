# 09 - RT1 Technical Specification: Acquisition Readiness, Soft Real-Time Architecture and AN1 Signal Processing

- **Status:** Research and specification only. **Not an authorization to implement RT1**, change production code, modify firmware or touch hardware. Implementation requires explicit owner authorization of a selected task (see `CLAUDE.md`, `AGENTS.md`).
- **Baseline:** `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5` (main, PR #35). Worktree branch `codex/batch-03a-rt1-readiness`.
- **Author / date:** Batch 03A Agent 6, 2026-12-17.
- **Companions:** [10 Signal-processing foundations](10_SIGNAL_PROCESSING_FOUNDATIONS.md), [11 Embedded-intelligence feasibility](11_EMBEDDED_INTELLIGENCE_FEASIBILITY.md), [12 AI/MCP readiness](12_AI_MCP_READINESS.md), [workstream report](workstreams/agent6-rt1-readiness.md), fixtures in [`fixtures/synthetic/an1-reference/`](../../../fixtures/synthetic/an1-reference/README.md).
- **Safety posture:** software-only. Gates `G1`-`G5` unpassed. Nothing here opens a port, talks to an adapter, flashes a device or sends CAN. All behaviour claims about the baseline were obtained by reading source and by an in-memory scripted transport; physical-adapter behaviour is **not verified** anywhere in this document and is called out where it matters.

---

## 1. Executive summary

RT1 (real-time multi-signal acquisition) and AN1 (deterministic signal analysis) both depend on **trustworthy timing, framing and per-ECU identity at the evidence layer**. Batch 02 fixed the recording/lifecycle/UI half (writer, snapshot reader, freshness per channel, bounded UI coalescing). It did not touch the *exchange layer* (`ElmResponseParser`, `ElmAcquisitionSession`, `ElmObservationSource`). Reading that layer and probing it with a scripted in-memory transport shows:

1. **Timing is a single, ambiguous number.** Each persisted record has one tick sampled *before* the request (and before the transport-lock wait). Write completion, first byte, response completion, admission and commit are not recorded. ECU measurement time is not observable at all. Audit finding `F-R1` is **still open and reproduced** (section 4).
2. **Framing loses and mis-assigns data.** Bytes after the first `>` in a chunk are silently discarded; after a timeout the late reply is consumed by the *next* command (reproduced: `010D` received `010C`'s payload, and the persisted raw envelope pairs the wrong request with the wrong payload); a lone ISO-TP First Frame is accepted as `Ok` with PCI bytes in the payload (section 5).
3. **Per-ECU identity is right in analysis, flattened in acquisition.** `MeasurementChannelKey`, `ChannelFreshnessTracker` and `ObdCapabilityTracker` are per `(operation/service, ECU)`; `ElmAcquisitionSession.DiscoveredSupportedPids` is a union across ECUs, and discovery evidence is persisted at fabricated tick `0` (section 6).
4. **Scheduling is a fixed round-robin** with no per-signal rate, no measured latency, no deadline accounting; the live-preview callback runs inline in the acquisition pipeline (section 7).
5. **AN1 can be specified now** with exact, independently verifiable expected values (section 8, fixtures), but it must not start before the time-semantics and framing defects above are resolved or explicitly tolerated with declared uncertainty (section 12).

Deliverables of this workstream: this specification, three companion documents, a workstream report, and committed independent Python reference fixtures (`an1_oracle.py`, `framing_oracle.py`, `capability_timing_oracle.py` with generated JSON). All fixtures are synthetic and deterministic and were re-run with `python -I ... --check`.

---

## 2. Evidence base and method

### 2.1 Source read in full (baseline `e5af2ae`)
`Core/Diagnostics`: `ElmObservationSource`, `ElmAcquisitionSession`, `ElmResponseParser`, `ElmOperationPolicy`, `ElmApprovedOperation`, `ElmAcquisitionObservation`, `ElmAcquisitionState`, `IElmTextTransport`, `ScriptedElmTransport`, `ObdCapabilityTracker`, `ObdCapabilitySummary`, `ObdCapabilityConflict`, `SignalSummaryStatistics`, `ObdRawEnvelopeV1` (header and validation), `DiagnosticEvidenceReference`. `Core/Acquisition`: `IObservationSource`, `RawObservationEvent`, `SampleObservationEvent`, `QualityEvent` (constructor rules), `SourceFailureKind`. `Core/Time`: `ClockSegment`, `ClockTimestamp`, `ClockArithmetic`, `FreshnessEvaluator`. `Core/Recording`: `RecordingCoordinator` (receipt validation and admission, partially), `CommitReceipt`. `Core/Replay`: `ISessionReader`, `ICommittedEvidenceReader`, `EvidenceSnapshotHeader`. `Storage.Sqlite`: `SqliteSchema` (table definitions), `SqliteSnapshotExporter` (header). `Desktop`: `MeasurementChannelKey`, `ChannelFreshnessTracker`, `BoundedUiUpdateCoalescer`, `ElmAcquisitionSessionRunner`, `IAcquisitionSessionRunner`, `AcquisitionLifecycleState`, and the observation handler in `AcquisitionMonitor.xaml.cs`. Contracts: `docs/contracts/EVIDENCE.md`. Audit: `docs/audit/04`, `10`, `11`; `docs/implementation/BATCH-02/09`, `12`; `docs/tasks/OVL-006B-R.md`.

**Not read in depth** (and therefore not claimed): `AcquisitionLifecycleController` (1,008 lines; only the state enum and the observation hook), `AcquisitionTruthfulnessTracker`, `LiveChannelChartBuilder`, `DedicatedSqliteSessionWriter`, `SqliteCommittedEvidenceReader`, `ReplayEngine`, firmware sources.

### 2.2 Probes executed (no hardware, no repository modification)
A throw-away console project in the session scratch directory (outside the repo) compiled a *copy* of `OpenVehicleLab.Core` sources and drove `ElmAcquisitionSession`/`ElmObservationSource`/`ElmResponseParser` with an in-memory scripted transport that releases replies after chosen virtual delays. Probe IDs `P1`-`P6` below refer to this harness. It is not committed (not an owned path); the observed outputs are recorded in `framing_expected.json` (`observed_baseline_behaviour`) and in section 3. No repository file was modified by the probes.

### 2.3 Master-plan finding IDs R01-R09
The "master plan" document named in the brief **was not found** in the repository or the sibling worktrees. The only `R01`-`R09` identifiers in the repo are the *inherited* findings ledger in `docs/tasks/OVL-006B-R.md` (recording/writer/reader reliability, resolved in the OVL-006B-R checkpoint, before Batch 02). Acquisition/real-time findings are in `docs/audit/04` (`F-R1`, `F-R2`) and desktop freshness findings in `docs/audit/06` (`F-D1`..`F-D5`). This document reconciles against those repo documents. If a different master plan exists outside the repo, the lead must supply it; the table in section 3 is keyed by the repo IDs.

---

## 3. Finding reconciliation

### 3.1 Resolved historical findings (do not repeat; RT1 builds on them)

| ID | Claim (short) | Status in repo | Relevance to RT1 | Agent 6 verification |
|---|---|---|---|---|
| R01 | Ambiguous commit acknowledgement | Resolved (OVL-006B-R) | RT1 "confirmed persistence" must use validated `CommitReceipt` | Read `RecordingCoordinator.cs` receipt validation (lines ~93-127): confirmed present |
| R02 | Operation outcome vs confirmed persisted state | Resolved | UI must keep preview vs committed distinct | Not re-run |
| R03 | Shutdown/cleanup deadlines | Restricted by contract | RT1 shutdown must respect cooperative cancel | Not re-run |
| R04, R05 | Writer transitions / metadata validation | Resolved | n/a | Not re-run |
| R06 | Snapshot reader single-use and bounds | Resolved | AI1 / committed-prefix reading builds on it | Not re-run |
| R07 | Batch ownership and quota | Resolved | n/a | Not re-run |
| R08 | Scenario configuration semantics | Resolved | n/a | Not re-run |
| R09 | Shared quality/loss rules | Resolved | RT1 quality events reuse `SourceFailureKind`/`QualityEvent` | Not re-run |
| F-D1 | Display overwrites terminal status | Resolved in Batch 02 | preview-vs-committed truthfulness exists | Read tracker usage only |
| F-D2 | Global freshness mixes channels | Resolved in Batch 02 | per `(Operation, ResponderEcu)` freshness exists | Read `ChannelFreshnessTracker` / `MeasurementChannelKey`: confirmed |
| F-D3, F-D4, F-D5, F-A1, F-S3 | lifecycle/session/context | Resolved in Batch 02 | out of RT1 scope | Not re-run |

Statement of limits: Agent 6 did **not** re-reproduce R02-R09 or F-D1/D3-D5; they are taken from the accepted ledgers. They are outside the exchange layer that this workstream probed.

### 3.2 Still-open findings relevant to RT1

| ID | Status | Evidence | Note |
|---|---|---|---|
| **F-R1** (pre-query `ticks` vs post-reply UTC) | **Open, reproduced (P6)** | Probe: `010C` reply delayed 400 ms; persisted tick `22444 us` while the reply completed ~480 ms later; next command stamped `504140 us`. Live `ObservedUtc` was 15:58:40.890 for `010C` (reply time) while its tick was request-time. | Audit severity Low; **for RT1/AN1 it is a High-impact timing-semantics problem** (section 4). |
| F-R2 (quota omits segment strings, `-shm`, B-tree overhead) | Open | audit `04` | Storage; not RT1 scope; at high channel rates quota margin matters (measure). |
| B17 (live native-producer backpressure) | Deferred | OVL-006B-R | Wire path, not ELM. |
| F-DG1, F-DG2, F-DG3, F-C1, F-S4, F-SEC1, F-FW1, F-FW2, F-T1, F-P1 | Open backlog | Batch 02 `09` | `F-DG3` (redaction gaps) **blocks AI1 exposure** (doc 12). `F-FW1` (unverified N16R8/16 MB) bounds doc 11. |

### 3.3 Newly found by Agent 6 (read + probe; none was in the audit)

Severity is for RT1/AN1 *evidence quality*, not product safety (software-only). "Reproduced" means observed with the scripted harness, not on a real adapter.

| ID | Sev. | Finding | Location (baseline) | Reproduced |
|---|---|---|---|---|
| **N1** | High | `ReadUntilPromptAsync` keeps its buffer in a local `StringBuilder` and returns `current[..promptIdx]`; every character after the first `>` in the accumulated text is **silently discarded** (no carry, no quality event). A single chunk holding two replies loses the second. | `ElmResponseParser.cs:21,38-41` | P1: `"41 0C 1A F8\r\r>41 0D 3C\r\r>"` returned only the first reply; second read found nothing. |
| **N2** | High | **No resynchronisation after a timeout.** `ExecuteApprovedCommandAsync` converts the timeout into a result and returns; the late reply stays in the transport and is read as the *next* command's reply. With a serial adapter, the stream is off-by-one until a later timeout absorbs it. The live decoder catches it (`UnrelatedResponse`, PID mismatch) but the **persisted raw envelope** pairs `RequestedParameter=0x0D` with the `41 0C ...` payload. | `ElmAcquisitionSession.cs:226-243,254-262`; `ElmObservationSource.cs:176-203` | P3: `010C` timed out at 100 ms (reply at 150 ms) -> `010D` got `010C`'s bytes -> next cycle `010C` got `010D`'s bytes -> recovered only after a further timeout. |
| **N3** | Medium | A lone ISO-TP First Frame (`7E8 10 14 49 02 ...`) is accepted as `Status=Ok`, `IsIsoTpReassembled=false`, payload = raw bytes **including PCI** (`1014490201314731`). The single-frame fast path falls through to `payload = [.. f]` for anything not matching `PCI 1..7` plus service byte `0x41..0x6F/0x7F`. A truncated multi-frame reply is therefore indistinguishable from a complete one. | `ElmResponseParser.cs:178-187` | P2 |
| **N4** | Medium | Error token plus data in the same reply returns the adapter error with **zero responders**, dropping valid data; and for non-`Malformed` failures the persisted evidence is only a `QualityEvent(UnknownGap, "elm.acquisition.<Status>")` - **the transcript is not persisted** (only the live callback sees `RawTranscript`). Post-hoc analysis cannot reconstruct why. | `ElmResponseParser.cs:131-138`; `ElmObservationSource.cs:270-290` | P5 |
| **N5** | Low | Headerless responder key is `"__anon_" + line.GetHashCode(...)`: `string.GetHashCode` is randomised per process (non-deterministic key, collision possible), and two **identical** headerless lines from different responders merge into one key and are rejected as `Malformed`. | `ElmResponseParser.cs:265` | P4 |
| **N6** | Medium | **Discovery evidence is persisted with a fabricated timestamp**: `new ClockTimestamp(1, 0)`. Discovery ran earlier, at connect, on a different stopwatch. This violates the `AGENTS.md` "no fabricated timestamps" rule in spirit (it is a placeholder, not a measurement). Also: only parses with `Status=Ok` are recorded (failed/NO DATA discovery ranges leave no evidence); a discovery timeout throws and faults the whole connect; `DiscoveredSupportedPids` is the **union** over all ECUs. | `ElmObservationSource.cs:122`; `ElmAcquisitionSession.cs:98-130` | P6 (`ticks_us=0` for discovery record) |
| **N7** | Medium | Tick semantics are `request-start proxy`, not request start: the stamp is read **before** `_transportLock.WaitAsync` and before the previous iterations' events were consumed through the `yield` boundary, so it includes lock wait and any consumer backpressure. All responders of one exchange and timeouts share it (a timeout is stamped at request time, not deadline). The segment is declared `clockKind="synthetic-elm-monotonic"`, `mappingUncertaintyNs=null`, though ticks come from the real `Stopwatch`. | `ElmObservationSource.cs:101,138,153` | P6 |
| **N8** | Medium | **Live preview callback runs inline in the acquisition pipeline** (`_onObservation?.Invoke` inside `ExecuteAndBuildEventsAsync`/`EmitLiveObservation`), before the raw events are yielded. A slow subscriber delays the next poll; there is no contract that callbacks are non-blocking. Today's Desktop handler is light (tracker lock + coalescer enqueue). | `ElmObservationSource.cs:199,221,255,278` | read only |
| **N9** | Medium | Scheduling has no per-signal rate: every polled operation is executed once per cycle (`foreach` over a fixed list) then `Task.Delay(_pollInterval)`. DTC scans occur only at start. Effective per-signal period = sum of exchange latencies + interval, unmeasured and not recorded. | `ElmObservationSource.cs:136-166` | read only |
| **N10** | Low | `ChannelFreshnessTracker` clock-discontinuity detection compares per-channel `RelativeTimestampTicks`; with a single `Stopwatch` the value cannot decrease, so on a real transport this path is only reachable via synthetic inputs. Its `ClockSegmentId` is tracker-local and unrelated to persisted `ClockSegment` ids. | `ChannelFreshnessTracker.cs:~452-470` | read only |
| **N11** | Medium (readiness) | `MeasurementChannelKey` lives in the **Desktop** assembly and embeds a session `AcquisitionContext`. AN1 (Core) needs a Core-level, session-independent signal-channel identity. | `Desktop/Acquisition/MeasurementChannelKey.cs` | read only |
| **N12** | Medium (readiness) | `ElmObservationSource.Descriptor` hard-codes `EvidenceOrigin.Synthetic`/`AcquisitionMethod.Generator`/`SyntheticDeclared` for any transport, including a future physical adapter. | `ElmObservationSource.cs:59-72` | read only |
| **N13** | Low (test infra) | `IElmTextTransport` has no discard/flush or timed-read primitive and `ScriptedElmTransport` signals silence as EOF (`null`), so silence-then-late-reply cannot be expressed without wall-clock delays. A virtual-time transport is needed for deterministic timing tests. | `IElmTextTransport.cs`, `ScriptedElmTransport.cs` | read only |

Probe caveat: my scripted transport is a FIFO with release times; it models a serial adapter that answers every command exactly once, in order. The behaviour of real ELM327/STN adapters when a command is written while one is outstanding (abort? queue? ignore?) is **not verified**: the ELM327 datasheet PDF could not be read by the fetch tool (encrypted/binary), so no adapter-specific claim is made. Section 5 therefore specifies the *safe* behaviour (do not write while a reply is owed) rather than relying on adapter semantics.

---

## 4. Topic A - Timing model

### 4.1 Stages and what the baseline records

| # | Stage (monotonic host clock unless noted) | Recorded today? | Where / how | Measurable with a small change? |
|---|---|---|---|---|
| 1 | Request start (decision to send) | Proxy only | persisted `ticks` of every raw/quality record, sampled before lock wait (N7) | Yes (stamp after lock acquire) |
| 2 | Write completion | No | - | Yes (`WriteCommandAsync` returns) |
| 3 | First byte received | No | - | Yes (first `ReadChunkAsync` non-empty) |
| 4 | Response completion (prompt seen) | No monotonic; `ObservedUtc` (wall clock) after parse, live callback only | `ElmAcquisitionSession.cs:238` | Yes |
| 5 | Host observation (parsed, decoded) | `ObservedUtc` (wall), live only, not persisted | callback | Yes |
| 6 | Storage admission (accepted by `BoundedEvidenceIngress`) | No | - | Yes (stamp in coordinator at admit; may block under backpressure) |
| 7 | Confirmed persistence (batch commit returned, receipt valid) | Session-level only (`commit_cursor`); no per-observation time | `RecordingCoordinator` receipt handling | Yes in memory per batch; **persisting it needs a schema/format decision** |
| 8 | ECU measurement instant | **Never observable** | - | **Not inferable** from OBD request/response; only bounded (4.3) |
| 9 | Session creation (wall) | Yes | `session.created_utc` | - |

### 4.2 Latencies and whether they are separable
With stamps 1-7: `write = t2-t1`; `adapter+ECU response = t3-t2` (**adapter processing, bus arbitration, ECU time and USB/serial latency are not separable**); `response transfer = t4-t3`; `parse = t5-t4`; `admission wait = t6-t5` (the backpressure signal); `persistence = t7-t6` (batched: includes batch fill wait up to `MaxBatchAge=100 ms` and one `synchronous=FULL` transaction). Reference numbers and the "only stage 1 recorded" case are in `capability_timing_expected.json` (`exchange_timing`).

### 4.3 Sample-time semantics (decision required)
The ECU measures at an unknown instant after the request was received and before the reply left. A host can only bound it: `[t_write_complete, t_response_complete]`. AN1 must carry a **nominal sample time and an uncertainty half-width**:

| Option | Nominal time | Pro | Con |
|---|---|---|---|
| A (recommended) | `t_response_complete` | the value is certainly known by then; matches `F-R1` audit recommendation; never in the future of the evidence | biased late by up to one latency |
| B | midpoint of `[t_write_complete, t_response_complete]` | minimises worst-case error (half-width) | requires stage 2 and 4; harder to explain |
| C | request start (today) | no change | biased early by the whole latency; includes lock wait and backpressure (N7) |

**Decision for owner (ADR candidate D-RT1-1):** adopt A with half-width `(t4 - t2)/2` recorded. For **historical v1 records** (only stage 1 recorded) AN1 must treat nominal time as `ticks` with an **unknown, one-sided uncertainty** (reply is later by an unrecorded latency ≤ configured command timeout). Per-signal analyses that need sub-latency accuracy (cross-signal alignment) must refuse v1 streams or declare the added uncertainty; they must not silently treat the v1 tick as the sample instant.

### 4.4 Proposed contract (not implemented)

```csharp
// Core, additive. All stamps are ticks of ONE registered ClockSegment (host Stopwatch, 1 MHz scaling as today).
public readonly record struct ExchangeTiming(
    long RequestStartTicks,        // after transport lock acquired, immediately before WriteCommandAsync
    long WriteCompleteTicks,
    long? FirstByteTicks,          // null when nothing arrived (timeout/no data)
    long? ResponseCompleteTicks,   // prompt observed; null on timeout/EOF
    long? HostObservedTicks);      // after parse+decode (live observation instant)
// Admission and commit stamps are runtime-only (not persisted in v1 of this contract):
public readonly record struct PipelineTiming(long StorageAdmittedTicks, long CommitConfirmedTicks, long FirstAppendIndex, long LastAppendIndex);
```
Persistence options for `ExchangeTiming` (requires ADR because it touches evidence formats):

| Option | Mechanism | Pro | Con |
|---|---|---|---|
| P1 (recommended) | New envelope version `ovl.obd.raw.v2` = v1 fields + optional timing block; record `ticks` := response-complete (or deadline for timeouts) | one record per exchange stays atomic; v1 decoding unchanged; digest covers payload bytes | decoders and replay must handle both versions; tick semantics differ by version (carry a version-derived `TickSemantics` enum) |
| P2 | Separate `RawBytes` timing record on channel `obd/elm/timing`, joined by `source_seq` | no envelope change | doubles record count; join bugs; ingress byte/record budget pressure |
| P3 | No persistence; live-only | zero format change | AN1 replay cannot reproduce live timing; defeats determinism |

Per-observation *confirmed persistence time* stays runtime-only in this spec (batch stamp mapped by append-index range; surfaced to the live view to upgrade `PreviewOnlyPending` rows per batch). It is not an evidence field because it describes the recorder, not the vehicle.

### 4.5 Acceptance criteria (timing)
- T-A1: with the virtual-time transport, stamps are monotonic non-decreasing and `t_request_start >= lock acquisition` for every exchange (property test).
- T-A2: a delayed-reply exchange (400 ms) persists tick >= request start + 400 ms (fixes `F-R1`); timeout persists tick == request start + `commandTimeout` (not request start).
- T-A3: a v1 record replays unchanged and reports `TickSemantics=RequestStartProxy`.
- T-A4: latencies from `capability_timing_expected.json -> exchange_timing[0]` reproduced exactly by the C# helper.

---

## 5. Topic B - Framing and transport

### 5.1 Requirements and rules
Adapter is **serial, one reply per command, in order** (assumption flagged: not adapter-verified). Therefore correlation is **FIFO**: the Nth prompt-terminated frame belongs to the Nth written command, whether or not it arrived late.

| Rule | Statement |
|---|---|
| R-F1 | The reader owns one persistent bounded buffer per transport (not per command). A frame body is the text before `>`; text after `>` belongs to the next frame and is **never discarded**. |
| R-F2 | Bound: `MaxResponseChars` (8192) applies to one frame body. Exceeding it emits an `Overflow` event, discards until the next `>` (`ResyncComplete`), and yields `QualityEvent(UnknownGap, "elm.framing.overflow")` - never a truncated "Ok". |
| R-F3 | EOF mid-frame emits `Eof(partial)` and faults the session (`TransportInterruption`); partial bytes are kept as diagnostic text, never decoded. |
| R-F4 | Timeout fires per exchange at `request_start + commandTimeout`. The command stays **owed** a frame. The session enters `Draining` and does **not write the next command** until the owed frame arrives (`LateFrame`, bound to the timed-out command) or `drainTimeout` (default = `commandTimeout`) elapses -> `ResyncFailed`: session `Faulted`, `QualityEvent(UnknownGap, "elm.acquisition.ResyncFailed")`, no automatic reconnect (existing contract: "never auto-reconnects"). |
| R-F5 | Cancellation (token) is not a timeout: it cancels intake, leaves the transport state for the disposal path, and records no `Timeout`. |
| R-F6 | A frame received while nothing is owed is `Unsolicited` (quality event; text retained, truncated to 256 chars like `Malformed`). Bytes pending before a write are drained and counted as `StaleBytes`. |
| R-F7 | **Unexpected responders**: lines whose responder ID is not in the (configured) expected set are kept as separate responders with `Responder=Unknown/Unexpected` flag; they never overwrite or merge into a known ECU. |
| R-F8 | A frame's decoded service/PID must echo the request (`service|0x40`, `pid`); mismatch -> outcome `UnrelatedResponse` is persisted **in the raw envelope's quality**, not only the live callback (fix for N2's persistence gap). |
| R-F9 | Multi-frame: First Frame length 8..4095, strict `2N` consecutive sequence modulo 16, truncated (`have < declared`) -> `TruncatedMultiFrame` (not `Ok`); single-frame length byte 1..7; padding after declared length is ignored; PCI bytes never appear in the application payload. |
| R-F10 | Error token with data: keep the data responders **and** record the adapter error (`PartialWithAdapterError`) - policy choice, see alternatives. |
| R-F11 | Headerless responders get ordinal keys `__anon_<n>` assigned in line order (deterministic, never merged); headerless multi-line ISO-TP is **unsupported** and reported as such. |
| R-F12 | The failed-exchange transcript (clipped to 256 chars) is persisted in the quality/raw record so post-hoc analysis can see *why* (N4). |

Alternatives considered:

| Design choice | Option 1 | Option 2 | Choice / reason |
|---|---|---|---|
| Resync after timeout | Wait for owed frame, bounded, then fault (R-F4) | Send a harmless command / bare CR to flush | **1**: option 2 needs adapter-specific semantics that are unverified and could violate `ElmOperationPolicy` ("no arbitrary send"); option 1 uses no new transmit. |
| Late frame after drain expiry | Fault the session | Reconnect automatically | **1**: existing contract forbids auto-reconnect; reconnection is an owner/operator decision. |
| Error + data (R-F10) | Keep data, flag error | Drop data (today) | **Keep**: dropping evidence violates "preserve immutable raw evidence"; a `PartialWithAdapterError` status lets AN1 exclude it from analysis explicitly. |
| Persist FIFO-late frame as the timed-out command's reply | Yes, as `LateResponse` with its true (late) timing | Discard | **Persist**: it is real evidence and bounds the real latency (> timeout). |

### 5.2 Fixtures (independent oracle)
`framing_oracle.py` -> `framing_expected.json` contains byte-level cases with exact expected outputs:

| Fixture | Demonstrates |
|---|---|
| `fragmented-1char`, `split-prompt` | chunk boundaries anywhere, including inside the prompt line |
| `two-frames-one-chunk`, `trailing-partial-then-completion` | R-F1 (baseline loses the second frame: N1) |
| `prompt-only-empty-body` | empty body -> later `NoData` classification, not an exception |
| `overflow-then-resync` | R-F2 with `max_chars=16` |
| `eof-mid-response` | R-F3 |
| session `all-on-time`, `late-reply-within-drain`, `reply-never-arrives`, `late-reply-after-drain` | R-F4 (virtual ms; FIFO correlation; `ResyncFailed` fault) |
| isotp `single-frame(-unpadded)`, `multi-frame-padded`, `first-frame-only-truncated`, `consecutive-sequence-gap`, `consecutive-missing-tail` | R-F9 (baseline accepts the lone FF as `Ok`: N3) |
| `response_echo_check` (`match`, `stale-pid`, `wrong-service`, `negative-response`) | R-F8 |

### 5.3 Test-infrastructure prerequisite (N13)
Add a `VirtualTimeElmTransport` (test-only, `Core.Tests` or `TestSupport`, owner-approved location) that takes a script `[(deliverAtVirtualMs, text)]`, a manually advanced clock, and an injected time source into `ElmAcquisitionSession`/framer (constructor-injected `TimeProvider`, available in .NET 8+). Without it timeout/late-frame tests need real `Task.Delay` and are slow and flaky.

### 5.4 Acceptance criteria (framing)
- F-1: every case in `framing_expected.json` reproduced exactly by the C# framer/assembler (golden test reads the JSON).
- F-2: baseline `ElmAcquisitionTests` (4 tests) still pass (no historical regression).
- F-3: property/fuzz test: for random chunkings of a valid stream (seeded), frame sequence is invariant.
- F-4: memory bound: buffer never exceeds `MaxResponseChars + chunk` (measured by test hook).
- F-5: a timed-out exchange never results in the next command receiving the previous reply (negative test = N2 repro).

---

## 6. Topic C - Per-ECU capability model

### 6.1 Principles
1. A capability statement is **evidence about an adapter conversation**, keyed by `(ResponderId, Service, Parameter)`. It says nothing about physical vehicle applicability (kept in the separate `VehicleDefinitionApplicabilityStatus`/verification ladder).
2. Never merge ECUs. The same parameter can be supported on one responder and unsupported or silent on another.
3. Never promote a named ECU from evidence whose responder is unknown. Unknown-responder evidence is counted in its own bucket (matches `ObdCapabilityTracker` behaviour for bitmaps).
4. `Unsupported` is never a value; `NoData` is not proof of unsupported (ECU busy, timeout, filtered).

### 6.2 State model (extends, does not replace, `CapabilityAvailability`/`ObdCapabilityTracker`)

```csharp
public enum CapabilityEvidenceState
{
    Unknown,              // no bitmap for the range, no positive/negative evidence
    DeclaredSupported,    // bitmap bit set, not yet observed positive
    DeclaredUnsupported,  // bitmap bit clear, never observed positive
    Observed,             // >=1 positive response from this responder (decoded or raw)
    Conflict,             // bit clear but a positive response was observed (existing ObdCapabilityConflict)
    Failed,               // supported/observed but >= N consecutive failures since last positive
}
public readonly record struct ResponderId(string Value)           // normalised "7E8" etc.; Unknown = "(unknown ECU)"
public readonly record struct SignalChannelId(byte Service, byte? Parameter, string SignalId, ResponderId Responder); // no session context
public sealed record ChannelCapability(
    SignalChannelId Channel,
    CapabilityEvidenceState State,
    int ConsecutiveFailures,
    long? LastPositiveAppendIndex,
    long? DeclaredByBitmapAppendIndex,        // evidence references, never invented
    ImmutableArray<DiagnosticEvidenceReference> Evidence);
public sealed record ParameterCapabilityView(    // aggregation for UI/AN1: list, never a single merged state
    byte Service, byte Parameter,
    ImmutableArray<ChannelCapability> PerResponder,
    int UnknownResponderPositiveCount,
    bool IsMultiResponder);                       // >= 2 responders Observed
```
Transitions (oracle `classify`): `positives>=1 & declared==False -> Conflict`; `failures>=N & (declared==True | positives>=1) -> Failed`; `positives>=1 -> Observed`; `declared==True -> DeclaredSupported`; `declared==False -> DeclaredUnsupported`; else `Unknown`. A positive resets `ConsecutiveFailures`. Threshold `N` is a parameter (fixture uses 3), persisted in the finding parameters, never a hidden constant.

Fixture `capability_timing_expected.json -> capability_model[0]`: two responders, same PID, bitmap `0x18188000` for `7E8` (PIDs 04,05,0C,0D,11), `7E9` supports only 04,05; a positive `0D` from `7E9` yields `Conflict`; an unknown-responder positive for `05` increments only the unknown bucket.

Multi-ECU polling (adapter returns several responders for one request) already yields several `ElmParsedResponderPayload`; the raw envelope carries `SourceEcu` per responder, so history is reconstructible from persisted evidence (positive/failed statuses derive from raw envelope kinds `CompleteApplicationPayload`, `QueryTimeout`, `QueryNoResponse`).

### 6.3 Required acquisition changes
- Replace `DiscoveredSupportedPids` (`ImmutableHashSet<byte>`) by per-responder discovery (`ImmutableDictionary<ResponderId, ...>`), keeping a compatibility union property marked obsolete for the Desktop until migrated.
- Persist discovery exchanges with **real** timing (execute discovery inside the recording window, or carry its own pre-recording segment) and record failed/empty discovery ranges (N6).
- Polling decisions may *consult* capability state to avoid known-`DeclaredUnsupported` channels per responder, but **only to reduce traffic**, never to hide evidence: an operator override polls anyway and records the outcome.

### 6.4 Acceptance criteria (capability)
- C-1: `capability_timing_expected.json` reproduced by `Core` classifier; `Conflict`, `Failed`, unknown-bucket cases pass.
- C-2: existing `ObdCapabilityTracker` tests still pass; new states are additive.
- C-3: negative test: unknown-responder positive never changes a named ECU's state.
- C-4: replay of a persisted multi-ECU session reproduces identical per-ECU states as live.

---

## 7. Topic D - Soft real-time architecture (inside the modular monolith)

### 7.1 Component view

```mermaid
flowchart LR
    subgraph Core["OpenVehicleLab.Core (portable)"]
        SCH["PollScheduler (new)<br/>per-channel period, EDF, slip accounting"]
        EXC["ElmExchangeEngine (refactor of Session+Parser)<br/>framer, FIFO correlation, timing stamps"]
        OBS["IObservationSource (existing)"]
        ING["BoundedEvidenceIngress (existing)"]
        COORD["RecordingCoordinator (existing)"]
        CAP["CapabilityEvidence (new, section 6)"]
        AN1["AN1 engine (new, pure)"]
    end
    subgraph Storage["Storage.Sqlite"]
        W["DedicatedSqliteSessionWriter"]
        DB[("session.ovl.sqlite<br/>WAL, synchronous=FULL")]
        RD["Committed reader<br/>(terminal today; prefix reader = T12)"]
    end
    subgraph Desktop["Desktop"]
        COAL["BoundedUiUpdateCoalescer"]
        FR["ChannelFreshnessTracker"]
        UI["AcquisitionMonitor"]
    end
    SCH --> EXC --> OBS --> ING --> COORD --> W --> DB
    EXC -. "non-blocking tap (bounded)" .-> COAL --> UI
    EXC -. "tap" .-> FR --> UI
    COORD -. "commit stamps (T10)" .-> UI
    DB --> RD --> AN1
    CAP --- EXC
```

Rules: (1) physical/ELM acquisition stays a *pull-controllable* source, so backpressure **pauses polling**; it never drops evidence (EVIDENCE.md section 6). (2) The live tap is a bounded, lossy-by-design **preview** and must be fed through a non-blocking hand-off (fixes N8): the exchange engine enqueues into a small bounded structure and returns; the existing coalescer is the consumer-side policy. (3) AN1 consumes **committed** evidence only; any live statistics are labelled preview.

### 7.2 Soft real-time scheduling

Single serial adapter => one exchange in flight => a single-server, non-preemptive scheduling problem. Let channel `i` have period `p_i` and measured exchange latency `L_i` (EWMA of observed `request_to_response`, section 4).

- **Utilisation:** `U = sum_i L_i / p_i`. Admission rule at configuration and every time latencies are re-estimated: reject/slow the schedule if `U > U_max` (proposed default **0.7**; a hypothesis to be validated by the measurement plan, not a measured value). `U <= 1` is necessary, not sufficient (non-preemption adds blocking by the longest exchange `max L`).
- **Dispatch:** earliest-deadline-first over channels, `deadline_i = next_due_i`. After an exchange, `next_due_i += p_i` (drift-free, not `now + p_i`). If `now > next_due_i + p_i` the occurrence is **skipped, not queued**: record `ScheduleSlip(channel, missedCount)`; never burst to catch up.
- **Priority classes:** `Critical` (fast channels, e.g. engine speed), `Normal`, `Background` (DTC scans, slow temperatures: period in seconds). Starvation rule: background gets a guaranteed slot after `K` critical exchanges.
- **Backpressure:** before issuing, `await ingress.CanAdmit(estimatedBytes)`; if blocked longer than `p_i`, count `BackpressureStall` and keep pausing (do not drop). Preview taps never block the scheduler.
- **Bounded memory:** per channel state `O(1)`; schedule table `O(C)`; pending-preview queue capped (existing `DefaultMaxPendingKeys = 256`).
- **Complexity:** dispatch with a binary heap `O(log C)` per exchange.
- **Alternatives:** (a) today's fixed round-robin: simplest, no rates, hides starvation; (b) thread-per-channel: invalid with one serial adapter (would need the transport lock anyway) and harder to make deterministic; (c) timer-driven per-channel `Task.Delay`: drift and bursts after stalls. **Choice:** single scheduler loop (EDF) = deterministic, testable with virtual time (`TimeProvider`).

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Dispatching: channel due
    Dispatching --> InFlight: lock acquired, write
    InFlight --> Idle: frame bound (OnTime)
    InFlight --> Draining: timeout (frame owed)
    Draining --> Idle: LateFrame bound
    Draining --> Faulted: drain expired (ResyncFailed)
    Idle --> Paused: ingress backpressure
    Paused --> Idle: capacity
    Faulted --> [*]
```

### 7.3 Committed snapshots and replay consistency
- Today `ISessionReader.OpenTerminalSnapshotAsync` serves **terminal** (finalized/recovered) sessions only. SQLite WAL gives each read transaction a consistent snapshot (readers do not block the writer; verified in the SQLite WAL documentation, access 2026-12-17), so a **committed-prefix reader** bounded by `commit_cursor` is feasible (task T12), with two constraints from the same page: keep read transactions short (a long reader stops checkpointing and the WAL can grow), and WAL requires a local filesystem.
- **Determinism:** AN1 results are a pure function of `(evidence records in append order, ClockSegments, parameters, algorithm version)`. No wall-clock, no thread timing, no parallel reductions with non-deterministic order, no culture-dependent formatting. Replay of the same snapshot must produce byte-identical canonical findings (golden digest like `OVL-CANON-1`).
- **Clock discontinuities:** Host monotonic ticks do not reset within a process, but a *new* `ClockSegment` must be announced on adapter reconnect/reset, on process restart (new session), and when `|d(UTC) - d(monotonic)|` exceeds a threshold (suspend/resume suspicion; whether `Stopwatch` counts suspended time on Windows is **not documented in the page read** - measure before relying on it). Windows, rates and correlations never span segments (`ClockArithmetic.DeltaTicks` throws; fixture `boot-reset-new-segment`).
- **Freshness:** per-channel freshness already exists (Batch 02). It is measured against *host receipt*; RT1 adds response-complete time and age relative to the nominal sample time.

### 7.4 Acceptance criteria (architecture)
- D-1: with the virtual-time harness and a 3-channel schedule (periods 100 ms, 500 ms, 2 s; latencies 30/30/60 ms) the dispatch order and `next_due` match a hand-computed table committed as a fixture.
- D-2: a stalled ingress pauses polling and records `BackpressureStall`; zero observations dropped.
- D-3: a slow preview subscriber (injected 50 ms) does not increase poll period (A/B against no subscriber within measured noise).
- D-4: replay of a finalized session through AN1 twice yields identical output (byte compare).

---

## 8. Topic E - AN1 deterministic signal-processing specification

Depth, derivations and failure modes are in [10](10_SIGNAL_PROCESSING_FOUNDATIONS.md). This section is the contract. Expected values: `an1_expected.json` (exact rationals).

### 8.1 Inputs, identity, eligibility
- Input: a sequence of `SignalSample(ChannelId, SegmentId, Ticks, Validity, FixedPointValue?, SourceAppendIndex, TickSemantics)` from committed evidence. Only `Validity == Valid` samples contribute to numeric statistics; `Missing/Invalid/Error/Timeout` contribute to **missingness** counters and gaps. A valid `0` is a value; absence never becomes `0`/`NaN` (EVIDENCE.md section 2).
- Domain: `FixedPointValue` (`mantissa * 10^scaleExponent`) is converted to `double` once at ingestion. Values beyond `2^53` in mantissa lose exactness: reject with `Insufficient` rather than rounding silently.
- Windows never span `ClockSegment`s or `lossGapAppendIndices`; timestamps from different segments are never subtracted.
- Nominal sample time follows 4.3; each sample carries `TickSemantics` and an uncertainty (half-width) that analyses may propagate or may refuse.

### 8.2 Window model
`SampleWindow(capacity n)` or `TimeWindow(duration T)`; both operate within one `(channel, segment)`. A **time window** `[t_end - T, t_end]` holds samples whose nominal times lie inside; eviction by time. Validity (all explicit parameters, no hidden defaults): `n_valid >= n_min`, `coverage >= c_min` (hold coverage, 8.5), `max_gap <= g_max`. Output carries `WindowValidity = {Valid, TooFewSamples, LowCoverage, ContainsGap, SegmentBoundaryTruncated}`; invalid windows produce **no number**.

### 8.3 Statistics (formulas; exact fixtures in `an1_expected.json`)

| Quantity | Definition | Algorithm | Time / memory | Notes |
|---|---|---|---|---|
| mean, M2, variance, stddev | `M2 = sum (x-mean)^2`; sample var `M2/(n-1)`, population `M2/n` | **Welford** online: `d = x - mean; mean += d/n; M2 += d*(x - mean)` | O(1) / O(1) per update | **Sum-of-squares is forbidden** (fixture A2: at offset 1e9 naive returns 0.0 where exact is 30) |
| merge of partitions | `n=nA+nB; mean=(nA*meanA+nB*meanB)/n; M2=M2A+M2B+d^2*nA*nB/n`, `d=meanB-meanA` | Chan-Golub-LeVeque pairwise | O(1) | weighted-average mean form (stable when `nA~nB`) |
| sliding **sample** window | variance of last `n` samples | **two-stack aggregator** (front stack of suffix aggregates, back running aggregate, `merge` on query); **no subtraction** | amortised O(1) / O(n) | Fixture A3 (1e9 offset, n=50): removal formula max rel. error `7.8e-9` vs two-stack `7.0e-10` |
| sliding **time** window | same, evicting by time | same structure keyed by time | amortised O(1) | exact recompute alternative: O(w) per evaluation, acceptable for w <= a few hundred |
| median | middle of sorted valid values (mean of two middles for even n) | `Array.Sort` of the window copy (O(w log w)) or order-statistics tree for large w | O(w log w) | exact, deterministic ties |
| MAD | `median(|x - median|)` | two sorts | O(w log w) | scaled `1.4826 * MAD` estimates sigma for Gaussian data; constant `1/Phi^-1(0.75)=1.482602218505602` (doc 10) |
| time-weighted mean (default: **sample-and-hold**) | `sum x_i * dt_i / sum dt_i`, `dt_i = min(t_{i+1}, t_i + H, t_end) - t_i` (H = max hold) | single pass | O(w) | polled values hold until the next reply; denominator is `sum dt_i` (covered time). Fixture B1 uses `H = infinity` (hold to `t_end`), so it does **not** exercise hold clipping; `D1` covers clipping via coverage. **Trapezoid is not default** (assumes linear change between polls) |
| time-weighted variance | `sum w_i (x_i - mu_w)^2 / sum w_i` with `w_i = dt_i` | West (1979) weighted Welford | O(1) update | reliability weights variant only with documented denominator |
| rate of change | finite difference `(x_{i+1}-x_i)/(t_{i+1}-t_i)` per consecutive valid pair in one segment; windowed OLS slope `sum(t-tb)(x-xb)/sum(t-tb)^2` | O(w) | noise amplification `Var = 2 sigma^2 / dt^2` (doc 10) | **endpoint average rate is not a derivative**: fixture B1 shows endpoint `5` vs OLS `3` vs pair rates `10,-5,20` |
| gap detection | interval `> g * p_expected` (explicit `g`, `p`) | single pass | O(w) | `D1`: `(2,5)` flagged with `g=2.5,p=1` |
| hold coverage | `sum clipped hold intervals / window length` | single pass | O(w) | `D1`: `11/14` |
| CUSUM (two-sided tabular) | `S+_i = max(0, S+_{i-1} + x_i - mu0 - k)`, `S-_i = max(0, S-_{i-1} + mu0 - k - x_i)`; alarm `S > h` | O(1)/sample | `k = delta*sigma/2`, `h` ~ 4-5 sigma rule of thumb (NIST handbook) | requires target `mu0` and `sigma` to be **explicit inputs** (estimated from a declared baseline window, never from the data under test) |
| Page-Hinkley (increase) | `m_t = sum (x_i - mean_i - delta)`; `M_t = min(0, m_1..m_t)`; `PH_t = m_t - M_t`; alarm `PH_t > lambda` | O(1)/sample | same family as CUSUM; `mean_i` is the running mean | primary source (Page 1954) **not accessed**; formula as implemented in the oracle is the normative definition for this project |
| correlation | Pearson `r = Sxy / sqrt(Sxx Syy)` over aligned pairs | O(n) | requires `n_pairs >= n_min`; else `InsufficientEvidence` | association only |
| regime stats | statistics computed per regime label from a conditioning signal held at the sample instant | O(w) | regimes never pooled (F1: stationary mean `232/3`, moving `179/2`, pooled `590/7`) | thresholds are parameters |

### 8.4 Alignment rules for cross-signal analysis
For signals A and B with different polling times: pair each A sample with the **latest B sample at or before it** with age `<= max_age` (zero-order hold, never interpolation, never a future B). Pairs outside `max_age`, before the first B, or across segments are **dropped and counted** (`no_prior_sample`, `stale`). Report `n_pairs`, `n_dropped_by_reason`, and the alignment uncertainty (sum of both samples' half-widths). If `n_pairs < n_min`: `InsufficientEvidence` (null), not `0`. Fixture `E1`: 4 pairs, `B = 2A+1`, `r = 1`; `max_age = 2/5` drops everything. Lag search (cross-correlation over shifts) is **out of scope** for AN1.0 (spurious-lag risk, doc 10).

### 8.5 Missingness
Counters per window: `n_valid`, `n_missing`, `n_invalid`, `n_error`, `n_timeout`, `n_unsupported_polls`. Missingness is reported alongside every statistic; there is **no imputation, interpolation or forward fill** of values. A window with high `Timeout` share carries `LowCoverage`.

### 8.6 Evidence-linked findings
```csharp
public sealed record AnalysisFinding(
    string FindingId,                 // deterministic hash of (kind, channels, window, params, algorithmVersion, snapshotDigest)
    string AlgorithmId,               // "an1.stats.welford.v1"
    ImmutableArray<SignalChannelId> Channels,
    int ClockSegmentId, long StartAppendIndex, long EndAppendIndex,
    ImmutableArray<(long First, long Last)> SupportingAppendRanges,   // evidence references
    ImmutableDictionary<string,string> Parameters,                    // all thresholds/params used
    FindingStatus Status,             // Detected | NotDetected | InsufficientEvidence
    double? Statistic, string? Unit,
    ImmutableArray<string> Limitations);   // e.g. "TickSemantics=RequestStartProxy", "n_dropped_by_reason=..."
```
Findings are **hypotheses derived from evidence**, never evidence themselves (EVIDENCE.md section 1). No probability/"confidence" numbers without a calibrated model; strength is the declared statistic. Every finding names the snapshot digest it was computed from.

### 8.7 Numerical contract
`double` throughout; fixed iteration order; no `Parallel`/PLINQ reductions; no culture-sensitive formatting; results canonicalised to 17 significant digits when serialised. Tolerances for conformance tests: variance/stddev relative `<= 1e-9` for inputs with `|mean|/stddev <= 1e9` (fixture A2/A3 Welford errors are `~1e-11`); time-weighted quantities and rates `<= 1e-12` relative on the small fixtures; integer outputs (counts, indices, gap lists) exact. Cross-platform parity (x64 vs arm64) is **not verified**; add a CI matrix leg before claiming it.

### 8.8 Applicability and failure modes (summary; full list in doc 10)
Non-stationary signals invalidate CUSUM/PH without a baseline; heavy quantisation (PID resolution) makes MAD zero for slowly varying channels (then `scaled MAD = 0`: use IQR or declare `Degenerate`); bimodal/regime-switching signals invalidate unconditioned variance; correlation of two trending signals is spurious; polling latency drift changes effective sampling and aliases fast dynamics; v1 timestamps (request-start proxy) bias cross-signal alignment by the unknown latency.

### 8.9 Acceptance criteria (AN1)
- A-1: every value in `an1_expected.json` reproduced by C# within section 8.7 tolerances; the JSON is read by the test (no re-derivation in test code).
- A-2: `Welford` at offset `1e9` meets `<= 1e-9`; a test that deliberately uses sum-of-squares fails (negative control).
- A-3: windows crossing a segment boundary or loss gap are truncated and flagged; no tick subtraction across segments.
- A-4: replay twice = identical canonical bytes.
- A-5: `InsufficientEvidence` returned (not `0`) for n < n_min, zero-variance correlation, empty regime.

---

## 9. Topics F and G (pointers)

- **F - embedded intelligence (ESP32-S3):** [11](11_EMBEDDED_INTELLIGENCE_FEASIBILITY.md). Recommendation: keep all analysis on the host now (option 1); lightweight integer features on the device only after `G1` and measurement (option 2, advisory); embedded inference research-only (option 3). **No performance numbers are claimed.**
- **G - AI/MCP readiness:** [12](12_AI_MCP_READINESS.md). Read-only, separate process, immutable digest-verified snapshots, bounded results, deterministic findings only, redaction gap `F-DG3` must be closed first; no MCP server implemented here.

---

## 10. Implementation task breakdown (each small and independently reviewable)

Each task is a candidate for a separate owner-authorized OVL task. Sizes: S (<= 1 day), M (2-3 days), L (> 3 days) - rough, not measured.

| ID | Task | Deps | Size | Owner decision? |
|---|---|---|---|---|
| T01 | `VirtualTimeElmTransport` + `TimeProvider` seam in session/source (test infra, N13) | - | M | no |
| T02 | Exchange timing stamps (stages 1-5) + `F-R1` fix for v1 semantics decision | T01, D-RT1-1 | M | **yes** (4.3) |
| T03 | `ElmFrameReader` persistent buffer (R-F1..F3), replaces `ReadUntilPromptAsync` | T01 | M | no |
| T04 | Timeout/owed-frame/`Draining`/`ResyncFailed` + FIFO correlation (R-F4..F6) | T03 | M | no (adds faulted path; review) |
| T05 | Parser hardening: truncated FF, error+data, ordinal anon keys, echo check persisted, transcript persisted (R-F7..F12, N3-N5) | T03 | M | **yes** for R-F10 policy and persisted-transcript format |
| T06 | Discovery evidence: per-responder, real timing, record failures (N6) | T02, T05 | M | no |
| T07 | `ovl.obd.raw.v2` envelope with timing block + replay/decoder compatibility | T02 | L | **yes** (evidence format, ADR) |
| T08 | `SignalChannelId`/`ResponderId` in Core; Desktop key adapts (N11) | - | S | no |
| T09 | `CapabilityEvidenceState` + `ChannelCapability` + tracker extension (section 6) | T05, T08 | M | no |
| T10 | Commit observer: per-batch commit stamps to the live view (upgrade preview rows) | - | M | no |
| T11 | `PollScheduler` (EDF, slip, backpressure, priority classes) | T02, T04, T10 | L | **yes** (changes polling semantics) |
| T12 | Committed-prefix reader (live AN1 input), short read transactions | - | M | **yes** (new reader contract) |
| T13 | AN1-0 primitives: Welford, Chan merge, two-stack window, median/MAD + fixture tests | T08 | M | no |
| T14 | AN1-1: time-weighted stats, rate, gaps, hold coverage, window validity | T13 | M | no |
| T15 | AN1-2: CUSUM, Page-Hinkley | T13 | S | no |
| T16 | AN1-3: alignment, Pearson, regimes | T14 | M | no |
| T17 | AN1-4: `AnalysisFinding` model + canonical serialisation + digest | T14, T15, T16 | M | **yes** (finding schema/ADR) |
| T18 | Performance harness (section 11) | T01, T11 | M | no |
| T19 | Descriptor provenance for physical adapters (N12) | G3 only | S | **yes**, gated |

```mermaid
flowchart TD
    T01 --> T02
    T01 --> T03 --> T04 --> T11
    T03 --> T05 --> T06
    T02 --> T06
    T02 --> T07
    T05 --> T09
    T08 --> T09
    T08 --> T13 --> T14 --> T16
    T13 --> T15
    T14 --> T17
    T15 --> T17
    T16 --> T17
    T02 --> T11
    T04 --> T11
    T10 --> T11
    T01 --> T18
    T11 --> T18
    T12 -.optional live analysis.-> T17
```
Suggested slicing: **Slice 1 (data trust):** T01, T03, T04, T05, T02. **Slice 2 (identity/capability):** T08, T09, T06. **Slice 3 (AN1 core, can run in parallel with Slice 1 using synthetic inputs):** T13-T16. **Slice 4 (scheduler/UI):** T10, T11, T18. **Slice 5 (formats):** T07, T17. AN1 primitives (T13-T16) are pure and independent of the exchange fixes, but **AN1 on real/v1 data must carry the declared uncertainty** until T02/T07.

---

## 11. Performance measurement plan (no results exist yet; none are claimed)

Principle: every number comes from a run of a committed harness (T18) on a recorded environment; hypotheses below are *candidates to confirm or reject*.

| Metric | Definition | Instrument | Workload | Statistic |
|---|---|---|---|---|
| Exchange latency stages | section 4 stamps | `Stopwatch.GetTimestamp` (resolution checked via `Stopwatch.Frequency`/`IsHighResolution`; `.NET` docs say counter-based when hardware supports) | scripted transport with injected latency distribution (fixed, uniform, long-tail) | p50/p95/p99/max per stage |
| Schedule jitter | `|actual_start - next_due|` per channel | scheduler hook | C in {1, 8, 21, 64}, periods 50 ms..5 s | p50/p99/max; miss rate |
| Deadline slip | count of `ScheduleSlip` per minute | counter | overload `U` in {0.5, 0.7, 0.9, 1.1} | rate; confirm/reject `U_max=0.7` hypothesis |
| Backpressure | stall count/duration; observations dropped (must be 0) | ingress hooks | slow writer injection (`SqliteWriterFaultHook`-style delay) | count, duration |
| Preview isolation | poll-period delta with 0 ms vs 50 ms subscriber | A/B | 21 channels | delta p50/p99 |
| Allocation | bytes/exchange | `GC.GetAllocatedBytesForCurrentThread` | steady state 60 s | bytes per exchange, Gen0 count |
| AN1 cost | time and allocation per window update/query | BenchmarkDotNet is **not** in the repo (no new packages): use the repo's existing `[Explicit]` benchmark style with `Stopwatch` | w in {50, 500, 5000}; C channels | ns/update, bytes |
| Storage | `RecorderThroughputBenchmarkTests` (exists, `[Explicit]`, unrun in audit) at 100/1,000/5,000 obs/s | existing | - | record actual |

Method: virtual-time runs for correctness (deterministic); **real-time** runs (real `Task.Delay`) for jitter; interleave A/B in one session, >= 30 repetitions, discard warm-up, record CPU model, power plan, concurrent load (other agents build on this machine), .NET and SDK versions, `Server GC` setting; report medians with min/max and state noise. Do not extrapolate scripted-transport numbers to physical adapters; physical latency characterisation belongs to `G3`.

---

## 12. Prerequisites

### 12.1 Before AN1 implementation starts
1. D-RT1-1 (nominal time semantics) decided; `TickSemantics` tag defined; v1 uncertainty policy chosen (4.3).
2. T08 `SignalChannelId` exists (N11) so AN1 does not depend on Desktop.
3. T03-T05 merged **or** AN1 documented as consuming only streams where framing defects cannot occur (synthetic/scripted) - never labelled as real-vehicle analysis.
4. Per-signal analysis policy (`expected period`, `max hold`, `n_min`, `c_min`, `g`) defined as data owned by the signal catalogue, not constants in code. No thresholds are invented in this document.
5. Oracle fixtures accepted by the owner/reviewer; tolerance contract (8.7) accepted.

### 12.2 Before AI1 (AI/MCP) starts
1. AN1 findings model (T17) stable and canonical-digested.
2. Terminal snapshot export with digest verification (exists) used as the **only** data source; redaction gap `F-DG3` closed; privacy review of every exposed field (doc 12).
3. Separate-process design approved; dependency-guard test (like `B19`) proposed; no reference to `ISessionWriter`, `System.IO.Ports`, `ElmOperationPolicy`.
4. Owner decision on remote-model data transfer (default: none) and on client targets (doc 12 section on compatibility).

---

## 13. Explicit exclusions

No implementation of RT1, AN1, a scheduler, MCP server or AI integration; no change to `src/`, `firmware/` or existing tests; no new packages or SDK pin changes; no serial port, adapter, ESP32, CAN, flashing; no measured-performance claims for any hardware; no claims about ELM327/STN adapter behaviour that were not verified (datasheet unreadable); no use of paywalled standards (ISO 15765/14229/15031/SAE J1979 text was **not** accessed; ISO-TP frame layout is cited from public secondary descriptions only); no decision on ADRs (all listed as owner decisions); no imputation/ML in AN1; physical gates `G1`-`G5` untouched.

---

## 14. Source register

Every external source consulted. **Access date for all: 2026-12-17** (system date confirmed with `date +%F`). "Read" = fetched through the tool-assisted page fetcher that summarises pages; quotes are not reproduced. Licences were not displayed by the fetched pages unless stated; where marked *not verified*, only short paraphrase is used and no text is copied.

| # | URL | Version / revision shown | Claim used | Applicability | Limitations | Licence |
|---|---|---|---|---|---|---|
| S1 | https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.stopwatch | page `updated_at` 2026-05-27; monikers up to net-11.0 | Stopwatch uses a high-resolution counter when available, else the system timer; `Frequency`/`IsHighResolution` expose precision; multiprocessor BIOS/HAL caveat | Timing model section 4 | Page says nothing on behaviour across system suspend (flagged as unverified) | *not verified* |
| S2 | https://www.sqlite.org/wal.html | SQLite WAL doc page (mentions releases up to 3.51.3, 2026-03-13) | readers see a consistent snapshot, writers do not block readers; long readers prevent checkpointing (WAL growth); WAL needs same-host filesystem; a rare WAL-reset bug affected 3.7.0-3.51.2, fixed 3.51.3 (backports 3.44.6, 3.50.7) | committed-prefix reader (7.3); **also relevant to the repo's SQLite version** | Repo's bundled SQLite version was **not checked** here; the WAL-reset bug note is a flag for the storage owner | *not verified* (SQLite is public domain; docs licence not stated on page) |
| S3 | https://modelcontextprotocol.io/specification/2026-07-28/server/tools and `/2025-06-18/server/tools` | revisions 2026-07-28 (latest seen) and 2025-06-18 | tool schema, `structuredContent`/`outputSchema`, servers MUST validate inputs, access-control, rate-limit, sanitise outputs; clients SHOULD confirm sensitive ops; annotations untrusted unless from trusted server | doc 12 | spec text paraphrased; 2026-07-28 introduces stateless requests and `_meta` fields | *not verified* |
| S4 | https://modelcontextprotocol.io/specification/latest | revision 2026-07-28 | key principles: user consent, data privacy (host must obtain consent before exposing user data), tool safety | doc 12 | - | *not verified* |
| S5 | https://modelcontextprotocol.io/docs/tutorials/security/security_best_practices | revision 2026-07-28 | confused deputy, token passthrough forbidden, SSRF, local server compromise (consent, sandbox, stdio), scope minimisation | doc 12 capability isolation | OAuth-centred; mostly for remote servers | *not verified* |
| S6 | https://modelcontextprotocol.io/docs/learn/client-concepts | 2026-07-28 | host vs client; roots and sampling deprecated as of 2026-07-28 | doc 12 | no client compatibility matrix on the page | *not verified* |
| S7 | https://docs.espressif.com/projects/esp-idf/en/stable/esp32s3/api-guides/external-ram.html | ESP-IDF **v6.1.1** (stable at fetch) | PSRAM mapping modes; `MALLOC_CAP_SPIRAM`; PSRAM inaccessible while flash cache disabled; DMA descriptors cannot be in PSRAM; transfers >32 KB fall back to PSRAM speed and evict cache; task stacks internal by default | doc 11 | **Repo firmware targets ESP-IDF v5.4.5**; behaviour for v5.4.5 may differ (not fetched for this page) | *not verified* |
| S8 | https://docs.espressif.com/projects/esp-idf/en/v5.4.5/esp32s3/api-reference/system/wdts.html | v5.4.5 | IWDT (tick-fed, detects blocked interrupts) and TWDT (idle-task monitoring, optional panic); configurable timeouts; IWDT default higher with PSRAM | doc 11 | numeric defaults not given by the page | *not verified* |
| S9 | https://docs.espressif.com/projects/esp-idf/en/v5.4.5/esp32s3/api-reference/system/esp_timer.html | v5.4.5 | `esp_timer_get_time` 1 us resolution, 52-bit, ISR-safe; task dispatch serialises callbacks (jitter), ISR dispatch lower latency; light-sleep catch-up | doc 11 | no jitter numbers (none claimed) | *not verified* |
| S10 | https://github.com/espressif/esp-nn | no release shown (master) | ESP-NN has s8 kernels for conv, depthwise conv 3x3/5x5, FC, add, mul, pooling; ESP32-S3 vector-instruction assembly; **vendor-reported** speedups | doc 11 | vendor numbers not independently verified; **none reproduced here** | Apache-2.0 (stated on page) |
| S11 | https://github.com/espressif/esp-tflite-micro | master, no release; supports IDF 5.3, 5.4, 5.5, 6.0 per page | TFLite Micro packaged as ESP-IDF component with ESP-NN kernels; examples | doc 11 | no version pin; operator coverage for a given 1D-CNN **not verified** | Apache-2.0 (stated) |
| S12 | https://developers.google.com/edge/litert/microcontrollers/overview (redirect from ai.google.dev) | no date on page | LiteRT/TFLM: no OS, no libc, no dynamic allocation, limited op subset, 32-bit, ESP32 ported | doc 11 | page does not discuss quantisation | *not verified* |
| S13 | https://www.itl.nist.gov/div898/handbook/pmc/section3/pmc323.htm | NIST/SEMATECH e-Handbook (no revision on page) | tabular CUSUM formulas, `k = delta*sigma/2`, `h = d*k`, rule of thumb `h` ~ 4-5 | AN1 CUSUM | iid assumption not stated explicitly by page | US-government work (not stated on page) |
| S14 | https://en.wikipedia.org/wiki/Algorithms_for_calculating_variance | no revision fetched | Welford update, West weighted variant, Chan pairwise merge, catastrophic cancellation example (4,7,13,16) | AN1 statistics | secondary source; **primary papers (Welford 1962; Chan, Golub, LeVeque 1979/1983; West 1979) not accessed** (paywalled/unfetched) | CC BY-SA (Wikipedia standard; not shown in fetch) |
| S15 | https://en.wikipedia.org/wiki/ISO_15765-2 | no revision fetched | SF/FF/CF/FC PCI nibbles; SF len 1-7; FF 12-bit length 8..4095; CF 4-bit sequence; FC block size and STmin | framing fixtures | public secondary description only; **timing parameters N_As/N_Bs/N_Cr not given by the page**; the standard itself not accessed | CC BY-SA |
| S16 | https://genai.owasp.org/llmrisk/llm01-prompt-injection/ | OWASP Top 10 for LLM Applications 2025, LLM01 | direct/indirect prompt injection; mitigations: constrain behaviour, deterministic output validation, least privilege, human approval for high-risk, segregate untrusted content, adversarial testing | doc 12 | no foolproof prevention (page says so) | *not verified* |
| S17 | https://developers.openai.com/api/docs/guides/developer-mode | no date; references MCP spec 2025-06-18 | ChatGPT custom MCP: SSE and streaming HTTP (and a secure tunnel), OAuth/none, respects `readOnlyHint`, confirmation for write tools, elevated-risk warnings; stdio not listed | doc 12 client compatibility | plan availability not stated on the page; a web search snippet from third parties disagreed on plan tiers (not relied on) | *not verified* |
| S18 | https://code.claude.com/docs/en/mcp | page cites Claude Code releases up to v2.1.345; 194,730 chars, only first 100,000 read | Claude Code MCP transports: stdio, HTTP (recommended remote), SSE (deprecated), WebSocket via config; scopes; prompt-injection warning for servers that fetch external content; per-request timeouts | doc 12 client compatibility | second half of page (including output-limit section) **not read**; behaviour of Claude Desktop/claude.ai connectors **not verified** | *not verified* |

**Fetch failures / unreadable:** ELM Electronics ELM327 datasheet PDF (https://www.elmelectronics.com/wp-content/uploads/2016/07/ELM327DS.pdf): the fetch tool received an encrypted binary PDF and could not extract text; **no ELM327 behaviour is cited**. A Microsoft docs page for `System.Threading.Channels` and the Wikipedia OBD-II PIDs page were not requested. SAE J1979, ISO 15765-2/-4, ISO 14229, ISO 15031 are paywalled; **not accessed**, not cited.

---

## 15. Fixture index

| File | Fixture ids |
|---|---|
| `an1_expected.json` | `A1-basic-stats`, `A2-numerical-stability`, `A3-merge-and-sliding-window`, `B1-time-weighted`, `C1-change-detection`, `D1-window-validity-and-gaps`, `E1-cross-signal-correlation`, `F1-operating-regime` |
| `framing_expected.json` | `framing` (7), `session_correlation` (4), `isotp_assembly` (6), `response_echo_check` (4), `observed_baseline_behaviour` |
| `capability_timing_expected.json` | `capability_model` (multi-ECU), `exchange_timing` (7-stage, baseline-only), `clock_segments` (boot reset) |

Re-run: `python -I <oracle>.py --check` from `fixtures/synthetic/an1-reference/` (exit 0 = matches committed JSON).
