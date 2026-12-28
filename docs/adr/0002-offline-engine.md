# ADR 0002 — Offline Evidence Engine Architecture (OVL-002–005)

- **Status:** Accepted (offline software direction for OVL-002–005)
- **Date:** 2026-12-07
- **Task:** OVL-001
- **Owner decision:** Accepted for offline software scope (OVL-002–005) on 2026-12-07; future hardware, desktop UI, enhanced profiles, licensing, and publication decisions remain deferred; unimplemented controls and all safety gates (`G0`–`G5`) remain unverified/unpassed.
- **Supersedes / refines:** Consolidates the offline software scope of [ADR 0001](0001-foundation.md) and supersedes the unmerged v0.2 draft notes for OVL-002 through OVL-005.

## Context

OpenVehicleLab needs a minimal, testable, hardware-free offline engine (Product v0.1: OVL-002–005) before any embedded firmware, physical vehicle adapter, desktop UI, or AI integration is built. Earlier v0.1 and v0.2 proposals introduced minor contradictions (storage assembly naming, origin vs replay conflation, single quality enum vs separated dimensions, premature projection tables, and an unnecessarily heavy 5-verb source lifecycle). This ADR consolidates only the decisions needed to implement OVL-002–005 cleanly; hardware, desktop UI, enhanced profiles, wire framing, and AI remain explicitly deferred.

## Proposed Decisions

### D1. Modular monolith & initial project boundaries (`OVL-002`)
- **Problem:** Need clear compile-time boundaries without creating speculative empty projects.
- **Proposed resolution:** Start in `OVL-002` with three projects: `src/OpenVehicleLab.Core`, `src/OpenVehicleLab.Cli`, and `tests/OpenVehicleLab.Core.Tests`. Deterministic simulation initially lives inside `Core`. Enforce via automated architecture tests that `Core` has zero references to storage, UI, serial/USB, or host assemblies.
- **Alternative:** Create `Infrastructure`, `Simulation`, `Contracts`, and `Desktop` projects upfront. *Not preferred:* creates empty/speculative assemblies and review overhead before vertical slices exist.
- **Consequences:** Fast clean builds; `Simulation` can be extracted later if distribution requires it.
- **Verification:** Clean `dotnet restore/build/test` and automated Core dependency-boundary test in `OVL-002`.
- **Reconsideration trigger:** `Core` gains a concrete external dependency needed only by simulation.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D2. `OpenVehicleLab.Storage.Sqlite` extraction (`OVL-004`)
- **Problem:** Persistence requires `Microsoft.Data.Sqlite`, which must not pollute `Core` or hide inside `Cli`.
- **Proposed resolution:** Introduce `src/OpenVehicleLab.Storage.Sqlite` and `tests/OpenVehicleLab.Storage.Tests` in `OVL-004` (only when persistence is implemented).
- **Alternative:** Name the project `OpenVehicleLab.Infrastructure`, or embed SQLite directly in `Cli`. *Not preferred:* `Infrastructure` invites a catch-all dumping ground; embedding in `Cli` couples storage to the command-line host and blocks reuse by future desktop/report hosts.
- **Consequences:** Single-purpose storage assembly implementing Core-owned ports.
- **Verification:** Architecture test confirming `Core` does not reference `Storage.Sqlite`; real-file SQLite tests in `Storage.Tests`.
- **Reconsideration trigger:** A second storage backend (e.g., segmented binary waveform store) is justified by measured benchmarks.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D3. Independent evidence dimensions (`OVL-003`)
- **Problem:** Prior drafts conflated `Replay` (execution mode) and `Imported` (acquisition method) with `Origin`, risking provenance corruption on replay or file import.
- **Proposed resolution:** Model five independent concepts: **Evidence origin** (`Synthetic | Physical | Unknown`), **Acquisition method** (`Generator | LiveAdapter | FileImport`), **Execution mode** (`Recording | Replay | Analysis`), **Representation** (`RawBytes | ReportedSample | DiagnosticResponse | WaveformBlock` — implementing only what the current slice needs), and **Provenance** (source, version, import metadata). See [docs/contracts/EVIDENCE.md](../contracts/EVIDENCE.md).
- **Alternative:** Single `SourceKind` enum (`Synthetic | Replay | Physical | Imported`). *Not preferred:* cannot represent a replayed synthetic file or an imported physical CSV without losing origin or faking raw bus provenance.
- **Consequences:** Slight type verbosity in exchange for lossless provenance across replay and import.
- **Verification:** Core invariant tests and replay/export provenance preservation tests in `OVL-003` and `OVL-005`.
- **Reconsideration trigger:** Concrete adapter cannot map cleanly onto these five dimensions.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D4. Independent quality dimensions (`OVL-003`–`004`)
- **Problem:** Collapsing `valid`, `missing`, `stale`, `unsupported`, and `error` into one enum mutates historical evidence and hides why a value is absent.
- **Proposed resolution:** Separate four concepts: **Capability availability** (`Supported | Unsupported | Unknown`), **Sample validity** (`Valid | Missing | Invalid | Error`, where `Valid(0)` is never equivalent to `Missing` and absent values carry no numeric sentinel), **Freshness** (computed at view/query time relative to a reference clock and policy, never persisted onto raw observations), and **Capture completeness** (`Complete | Incomplete` + structured reasons, independent of operational outcome).
- **Alternative:** Single nullable `double?` + single `Quality` enum. *Not preferred:* conflates capability absence with transient read failure and bakes view-time staleness into historical records.
- **Consequences:** Every decoder, export, and future UI must explicitly handle absence without defaulting to `0`.
- **Verification:** Core tests for `Valid(0)` vs `Missing` vs `Unsupported` vs `Invalid`, virtual-clock freshness tests, and incomplete-on-normal-stop tests.
- **Reconsideration trigger:** Measured usability issues in export or reporting contracts.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D5. Clock segments & append-order semantics (`OVL-003`–`004`)
- **Problem:** UTC wall-clock jumps, device resets, and multi-source clocks break naive timestamp sorting.
- **Proposed resolution:** Writer-assigned strictly monotonic `AppendIndex` is the authoritative local recording order. Every timed observation references a registered `ClockSegment` (`SegmentId`, `SourceId`, `ClockKind`, `TickFrequencyHz`, optional `BootId`, resolution/uncertainty). A segment must be registered before dependent records are persisted. Never subtract ticks across segments or invent cross-device synchronization. Use deterministic integer virtual ticks in v0.1.
- **Alternative:** Order by UTC timestamp or single monotonic counter per session. *Not preferred:* breaks across NTP jumps, device resets, and multi-source captures.
- **Consequences:** Explicit segment registration step in source and storage contracts.
- **Verification:** Reset, duplicate, same-timestamp tie-break, and backward-UTC tests in `OVL-003` and `OVL-004`.
- **Reconsideration trigger:** Measured synchronization protocol added for future multi-instrument capture (e.g., scope correlation).
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D6. Minimal single-use source abstraction (`OVL-003`–`004`)
- **Problem:** A 5-verb stateful lifecycle (`Prepare/Start/Read/Stop/Dispose`) creates many invalid intermediate states while physical adapters do not yet exist.
- **Proposed resolution:** Single-use `IObservationSource : IAsyncDisposable` created per recording via a factory, exposing `SourceDescriptor` and `IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken)`. Guard against second or concurrent enumeration (`InvalidOperationException`); no automatic re-arm; no arbitrary `Send(byte[])` API. Replay uses a read-only composition path with no physical adapter types.
- **Alternative:** Multi-verb reusable source interface with `Connect/Prepare/Start/Stop/Reset`. *Not preferred:* unnecessary state-machine surface in v0.1 and encourages long-lived mutable device singletons.
- **Consequences:** Clean ownership; physical adapters later encapsulate connect/handshake inside their own factory/open step before returning a single-use capture stream.
- **Verification:** Multiple-enumeration, concurrent-enumeration, startup-fault, cancellation, and exact-once disposal tests in `OVL-003`/`004`.
- **Reconsideration trigger:** Real physical adapter in Track B/C demonstrates a concrete need for an explicit pre-stream prepare handshake on the shared Core port.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D7. Bounded ingress, backpressure & loss accounting (`OVL-004`)
- **Problem:** `System.Threading.Channels.BoundedChannel<T>` bounds item count only, not total memory; silent drops violate evidence honesty; writer faults can deadlock blocked producers.
- **Proposed resolution:** Enforce **both** max queued item count and max total queued payload bytes (plus max single-record size checked before allocation/copy, overflow-safe accounting, and exact-once release on dequeue/cancel/fault). For controllable offline sources, wait on backpressure and respect cancellation; for overload/future non-pausable sources, record explicit `QualityEvent` loss with stage/scope and known or unknown count, and mark session incomplete. Propagate writer faults immediately to cancel/complete ingress without deadlock.
- **Alternative:** Unbounded channel or `BoundedChannelFullMode.DropOldest`. *Not preferred:* risks OOM or silent unrecorded evidence loss.
- **Consequences:** Slightly more ingress bookkeeping in exchange for deterministic memory bounds and truthful loss reporting.
- **Verification:** Count-limit, byte-limit, oversize-rejection, writer-fault-no-deadlock, and overload tests in `OVL-004`.
- **Reconsideration trigger:** Profiling proves accounting overhead is a bottleneck at target rates (benchmark first).
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D8. Dedicated SQLite writer, raw-only v0.1 schema, commit cursor & recovery (`OVL-004`)
- **Problem:** `Microsoft.Data.Sqlite` async ADO.NET methods execute synchronously; premature projection tables bloat v0.1; a separate mutable manifest file can diverge from the database; crash recovery must not corrupt an active writer.
- **Proposed resolution:** One SQLite database per session (`<workspace>/sessions/<opaque-id>/session.ovl.sqlite`). Minimal 4-table raw-only schema (`session`, `metadata`, `clock_segments`, `records`) — no persisted projections or findings tables in v0.1. One dedicated background writer owns the write connection, batches inserts, and updates `commit_cursor` in the **same transaction**. Candidate pragmas: `WAL`, `synchronous=FULL`, `foreign_keys=ON` (verified at runtime). Persist `Incomplete` before intake; finalize under a separate bounded cleanup token. Authoritative session manifest lives inside SQLite; external manifests are generated only on finalized consistent exports (via SQLite online backup / finalized snapshot, never copying a live WAL file). Recovery distinguishes an active writer (exclusive lock check) from an abandoned/crashed session before reporting `Crashed / Incomplete`.
- **Alternative:** Single shared database for all sessions, EF Core, persisted decoded tables in v0.1, or dual live JSON+SQLite manifests. *Not preferred:* increases lock contention, migration coupling, and manifest drift.
- **Consequences:** Projections are computed purely on read in `OVL-005`, proving raw evidence is authoritative.
- **Verification:** Rollback-cursor test, child-process kill tests (before commit, after commit, before finalization), active-writer exclusivity test, disk-quota/error test, and snapshot restore test in `OVL-004`.
- **Reconsideration trigger:** Benchmarks fail throughput targets or multi-session search requires a rebuildable local index cache.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D9. Canonical serialization & three distinct hashes (`OVL-003` & `OVL-005`)
- **Problem:** Hashing SQLite file bytes fails across runs/versions; mixing raw evidence and decoded output breaks provenance when decoders evolve.
- **Proposed resolution:** Define normative `OVL-CANON-1` format in [docs/contracts/CANONICAL.md](../contracts/CANONICAL.md) using unambiguous length-prefixed UTF-8 framing and SHA-256, with explicit clock-segment metadata, terminal/completeness scope marker, and explicit field exclusions (`SessionId`, wall-clock timestamps, paths, SQLite bytes). Separate **Evidence digest**, **Interpretation digest**, and **Artifact checksum**. Explicitly disclaim authenticity/tamper-proofing/legal chain of custody.
- **Alternative:** Hash SQLite file bytes or tab-separated text lines. *Not preferred:* SQLite layout is nondeterministic; unescaped tab-separated text is ambiguous.
- **Consequences:** Stable cross-platform semantic digests verifiable in CI (Windows + Ubuntu).
- **Verification:** Independent golden vectors, cross-OS CI digest equality test, and v1-vs-v2 decoder test proving evidence digest stays constant while interpretation digest changes (`OVL-005`).
- **Reconsideration trigger:** Encoding ambiguity or new record kinds require `OVL-CANON-2`.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D10. Deterministic simulator & minimal synthetic binary decoder (`OVL-003` & `OVL-005`)
- **Problem:** Demonstrating "reinterpret without destroying original observations" requires raw bytes, not only pre-decoded numbers, without building an OEM profile framework.
- **Proposed resolution:** Use simple deterministic integer/fixed-point virtual-time scenarios with a versioned PRNG and independently specified expected outcomes (not an engine physics simulator). Include one tiny, explicitly synthetic fixed-size binary payload format with two reviewed synthetic decoders (`v1` and `v2`) to prove raw immutability and versioned reinterpretation in `OVL-005`.
- **Alternative:** Pre-decoded synthetic numbers only, or building a full declarative OEM profile DSL in v0.1. *Not preferred:* numbers-only cannot prove reinterpretation; a full DSL is premature complexity.
- **Consequences:** Proves the core product thesis end-to-end with zero OEM data or complex frameworks.
- **Verification:** Independent golden vectors for synthetic binary decode v1/v2; evidence digest unchanged while interpretation digest changes.
- **Reconsideration trigger:** Product v0.2 adds declarative synthetic/documented definitions.
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D11. CLI-first product surface & exit semantics (`OVL-002`–`005`)
- **Problem:** Need a scriptable, hardware-free product before committing to a desktop UI framework.
- **Proposed resolution:** Initial v0.1 CLI surface: `ovl --help`, `ovl simulate`, `ovl inspect`, `ovl replay --digest`, `ovl export --format csv`. Separate human diagnostics (`stderr`) from machine-readable output (`stdout`). Successfully inspecting an incomplete session returns `0` (success) unless a strict completeness flag is explicitly requested; operational/validation/integrity failures return documented distinct nonzero codes.
- **Alternative:** Build desktop UI first, or treat any incomplete recording as a CLI inspect error. *Not preferred:* couples engine design to UI framework and breaks scripting when inspecting known-incomplete captures.
- **Consequences:** Every v0.1 claim is reproducible from a terminal and testable in CI.
- **Verification:** CLI end-to-end smoke, exit-code, and cancellation tests in `OVL-002` and `OVL-005`.
- **Reconsideration trigger:** UX needs require additional commands in Product v0.2 (`verify`, `reinterpret`, `diff`, `report`, `doctor`).
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

### D12. Deferred desktop selection & parallel hardware/software tracks
- **Problem:** Coupling offline software progress to custom ESP32 hardware design or premature WPF/Avalonia choice creates avoidable blockers.
- **Proposed resolution:** Defer desktop toolkit selection (WPF vs Avalonia vs WinUI) until a replay-only spike after `OVL-005`. Separate future delivery into Track A (Software), Track B (Practical vehicle data — bounded imports & reviewed existing interfaces), and Track C (Embedded ESP32 engineering), all governed by [docs/SAFETY.md](../SAFETY.md). Keep wire framing (`COBS/CRC-32C` vs length-prefix/resync) unfrozen until `OVL-006`.
- **Alternative:** Lock WPF now or require custom ESP32 hardware before real-data work. *Not preferred:* blocks real value on unverified hardware/electrical gates and locks UI before requirements are tested.
- **Consequences:** Clear, independent progress without weakening any physical safety gate.
- **Verification:** Roadmap and task brief consistency review (`OVL-001`).
- **Reconsideration trigger:** `OVL-005` completion (triggers desktop spike) or owner hardware/board verification (triggers `OVL-006`).
- **Owner decision:** Accepted (offline direction, 2026-12-07; unimplemented controls remain unverified).

## Validation & Limitations

No code, builds, benchmarks, or hardware tests have been executed for this ADR. All controls and invariants above remain **proposed and unverified** until implemented and tested in `OVL-002`–`OVL-005`.
