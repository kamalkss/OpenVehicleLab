# Evidence, Lifecycle & Storage Contract — Accepted for Product v0.1

- **Status:** Accepted by owner for Product v0.1 offline scope (2026-12-08)
- **Related:** [ADR 0002](../adr/0002-offline-engine.md) · [Canonical & Replay Contract](CANONICAL.md) · [Safety Gates](../SAFETY.md)

This document is the single authoritative contract for evidence semantics, data quality, clocks, source ownership, bounded recording, session lifecycle, SQLite storage, and CSV export/import in Product v0.1 (`OVL-002`–`005`).

---

## 1. Independent evidence dimensions

Never collapse origin, acquisition method, execution mode, and representation into a single enum.

| Dimension | Meaning | Candidate values |
|---|---|---|
| **Evidence origin** | Where the evidence originally originated | `Synthetic`, `Physical`, `Unknown` |
| **Acquisition method** | How OpenVehicleLab obtained it | `Generator`, `LiveAdapter`, `FileImport` |
| **Execution mode** | What OpenVehicleLab is currently doing | `Recording`, `Replay`, `Analysis` |
| **Representation** | What form of evidence is actually available | `RawBytes`, `ReportedSample`, `DiagnosticResponse`, `WaveformBlock` |
| **Provenance** | Identity and attribution metadata | Source ID/version, generator/seed or import metadata, verification status |

Invariants:
- Replaying evidence never alters its `EvidenceOrigin` (e.g., replayed `Synthetic` remains `Synthetic`; replayed `Physical` remains `Physical`).
- Importing a file never fabricates raw bus bytes when only decoded/reported values were present, and never establishes verified physical origin merely because a file claims it.
- Implement only the representations needed by the current slice (`OVL-003`: synthetic observation + minimal synthetic `RawBytes` + quality events; defer CAN frames, diagnostic responses, and waveform blocks until their authorized slices).

### Original observations vs. derived interpretations
1. **Original observation** — immutable recorded evidence.
2. **Decoded sample** — pure projection carrying decoder identity, decoder version, definition version/hash, source observation reference (`AppendIndex`), unit, validity, and applicability.
3. **Derived calculation** — explicitly declares its derivation and inputs.
4. **Diagnostic finding** *(future)* — hypothesis linked to supporting observations, operating conditions, alternatives, missing discriminating evidence, and uncertainty.

Correcting a decoder never mutates original evidence.

---

## 2. Independent quality dimensions

Never collapse these four concepts into one enum:

1. **Capability availability** (`Supported | Unsupported | Unknown | NotApplicable`): whether a source can provide a signal. `Unsupported` is not a measurement value.
2. **Sample validity** (`Valid | Missing | Invalid | Error | Timeout`): whether an observation carries a usable value. **Valid zero (`0`) is distinct from `Missing`.** Absent values must not carry numeric sentinels (`0`, `-1`, `""`, `NaN`).
3. **Freshness** (`Fresh | Stale | Indeterminate`): calculated at query/view time relative to a reference clock, observation timestamp, signal policy, and clock-domain compatibility. Never mutate historical observations to store view-time staleness.
4. **Capture completeness** (`Complete | Incomplete` + structured reasons): describes recording coverage within the declared capture scope, separate from operational outcome. Candidate reasons: `KnownSourceLoss`, `UnknownSourceLoss`, `QueueOverflow`, `TransportInterruption`, `UncleanShutdown`, `StorageFailure`, `IncompleteFinalization`, `UnknownTail`, `InvalidImportedEvidence`.
   - Legitimate `Unsupported` signals do not imply recorder loss.
   - Never double-count overlapping stage loss counters.

---

## 3. Domain invariants, fixed-point values & immutable ownership

- **Identifier syntax:** ASCII `[A-Za-z0-9._:/-]`, 1 to `128` UTF-8 bytes; general text fields max `1,024` UTF-8 bytes; strict UTF-8 without BOM.
- **Validation:** Enforce invariants in constructors/factories (reject empty/whitespace IDs, null required references, invalid enum values, out-of-range limits). Guard against `default(struct)` bypassing validation.
- **Fixed-point representation (`OVL-003`):** Signed 64-bit integer `Mantissa` (`Int64`) + signed 8-bit decimal `ScaleExponent` (`SByte`, allowed range `-18` to `+18`, representing `Mantissa × 10^ScaleExponent`). Original reported precision is preserved verbatim (e.g., `895 × 10^-1` and `8950 × 10^-2` are distinct original evidence).
- **Quality truth table:** `Valid` MUST carry a value; `Missing`, `Invalid`, `Error`, and `Timeout` MUST NOT carry a value; `Unsupported` capability MUST NOT carry a fabricated `Valid` measurement.
- **Immutable raw ownership:** Validate maximum payload size (`65,536` bytes = `64 KiB` default cap) **before** copying into `ImmutableArray<byte>`. Never expose mutable backing arrays; mutating caller buffers after admission must not alter admitted evidence.
- **Resource bounds (explicit units, in-memory `OVL-003` defaults):** Max records `100,000`, max total admitted payload bytes `16,777,216` (`16 MiB`), max clock segments `1,024`, max completeness reasons `64`, checked arithmetic on all event/byte calculations.

---

## 4. Source abstraction & single-use ownership

Candidate minimal Core port (illustrative until `OVL-003` implementation):

```csharp
public interface IObservationSource : IAsyncDisposable
{
    SourceDescriptor Descriptor { get; }
    IAsyncEnumerable<SourceEvent> ReadAsync(CancellationToken cancellationToken);
}
```

Contract rules:
- **Single-use ownership:** One source instance per recording; no second or concurrent enumeration (throw `InvalidOperationException` if attempted — note that calling `ReadAsync` may defer execution until `GetAsyncEnumerator` is invoked, so guards must enforce single consumption at enumeration start).
- **No automatic re-arm:** A stopped, cancelled, or faulted source cannot resume.
- **No arbitrary `Send(byte[])` API** anywhere in Core.
- **Replay isolation:** Replay composition cannot instantiate or reference physical adapters.
- **Size bounds:** Validate maximum observation payload size before allocating/copying.
- **Disposal:** Reverse-order cleanup on partial startup failure; idempotent `DisposeAsync`.

---

## 5. Time, clocks & ordering

Distinguish source monotonic clock, host monotonic clock, UTC wall clock, replay virtual time, and future oscilloscope sample clock.

- **ClockSegment:** Must be registered before any persisted observation references it. Carries `SegmentId`, `SourceId`, `ClockKind`, `TickFrequencyHz` (> 0), optional `BootId`, timing resolution, and optional mapping uncertainty.
- **Authoritative local order:** Writer-assigned strictly monotonic `AppendIndex` (`1, 2, 3, ...`). Append order is not proof of exact physical chronological order across independent devices.
- **Separate counters:** Keep `AppendIndex`, `SourceSequence` (scoped by source + segment), `SourceTimestamp` (virtual/device ticks), and optional `HostUtcTimestamp` distinct.
- **Discontinuities:** Device reset or source restart starts a new `ClockSegment` (do not classify post-reset sequence `0` as duplicate); UTC moving backward never alters `AppendIndex` order or monotonic durations; cross-segment tick subtraction is forbidden; cross-source clock alignment is never invented.
- **Tie-breaks (v0.1):** Deterministic integer virtual ticks with explicit stable tie-break ordering (e.g., scenario signal/fault declaration order) for events sharing the same logical tick.

---

## 6. Bounded recording pipeline

Logical flow: `Source -> Validation & ownership -> Bounded ingress -> Recording coordinator -> Single SQLite writer -> Atomic commit -> Committed cursor -> Independent readers`.

- **Resource bounds:** Enforce maximum queued item count, maximum total queued payload bytes, maximum single-record size, maximum in-flight batch size, single concurrent writer per session, storage quota, and bounded cleanup duration. Use overflow-safe byte accounting with exact-once release on dequeue, cancellation, or fault (`.NET` `BoundedChannel<T>` bounds item count only).
- **Backpressure:**
  - *Controllable offline sources:* wait when capacity is full and respect cancellation; do not discard evidence for speed.
  - *Overload / future non-pausable sources:* count drops explicitly, emit stage-scoped `QualityEvent` loss records (known or unknown count), mark session `Incomplete`, and stop safely when integrity cannot be maintained. Never silently `DropOldest`.
  - *Future UI / analyzers:* coalesce or catch up from committed cursor without blocking the writer.
- **Loss accounting:** Stage-local counters (`received`, `accepted`, `committed`, `rejected`, `known_lost`, `unknown_lost`). Never invent an exact count after a crash before commit — represent unknown loss explicitly.
- **Error propagation:** A writer fault must promptly fail/complete ingress and cancel intake so producers never deadlock on a full queue.

---

## 7. Session state machine & recovery

Distinguish **runtime state** (`Created -> Recording -> Draining -> Finalized`, plus `Faulted` from any active state), **operational outcome** (`StoppedNormally | Cancelled | Faulted | Interrupted | Crashed`), and **completeness** (`Complete | Incomplete` + reasons).

Rules:
- Persist session header as `Created` / `Incomplete` **before** reading the source.
- Cancellation stops source intake; draining and finalization run under a **separate bounded cleanup token** (not the already-cancelled intake token).
- Mark `Complete` **only** when the declared capture scope ended appropriately, all accepted evidence committed, finalization committed cleanly, and zero known/unknown loss conditions occurred.
- **Recovery ownership:** Do not assume every database still marked `Created` or `Recording` is crashed — it may have an active writer. Recovery must verify exclusive writer ownership (lock check) before classifying an abandoned session as `Crashed / Incomplete(UncleanShutdown)`. Never auto-resume physical requests.

---

## 8. SQLite persistence (`OVL-004`)

- **Topology:** One SQLite database per recording session in a user-private workspace outside Git (`<workspace>/sessions/<opaque-session-id>/session.ovl.sqlite`). No global session catalogue in v0.1.
- **Minimal authoritative 4-table schema:**
  1. `session` (opaque ID, origin, acquisition method, source metadata, lossless `seed_u64 TEXT`, runtime state, operational outcome, completeness, reasons, `commit_cursor`, effective non-secret settings).
  2. `metadata` (`schema_version`, `canonical_version`, app/generator version).
  3. `clock_segments` (`segment_id`, `source_id`, `clock_kind`, `tick_frequency_hz`, `boot_id`, resolution/uncertainty, `started_at_append`).
  4. `records` (`append_index` PK, record kind, `segment_id` FK, `ticks`, channel, `source_seq`, immutable payload blob, quality kind, `known_count` nullable).
  - Do **not** add persisted decoded projections or findings tables in v0.1; projections are rebuilt on read in `OVL-005`.
- **Single dedicated writer:** Because `Microsoft.Data.Sqlite` async methods execute synchronously, one dedicated background writer owns the write connection, batches inserts, and updates `commit_cursor` in the **same transaction**. Rollback never advances `commit_cursor`. Never blindly retry an ambiguous commit; consult persisted state on recovery.
- **Candidate PRAGMAs (verify at runtime in `OVL-004`):** `journal_mode = WAL`, `synchronous = FULL`, `foreign_keys = ON`. Check actual returned journal mode. Distinguish guarantees established by rollback tests, process-kill tests, OS failure tests, and unrun physical power-loss tests.
- **Manifest & snapshots:** Authoritative session manifest lives inside SQLite (no dual live mutable manifest file). Export consistent snapshots via SQLite online backup API or a finalized database — never copy only a live WAL main file.

---

## 9. CSV export & future bounded import

- **CSV export (`OVL-005`, format `ovl-csv-1.0`):** Long-form rows with documented columns: `append_index`, `record_kind`, `origin`, `acquisition_method`, `segment_id`, `ticks`, `signal_id`, `value` (empty when absent — never `0`), `unit`, `validity`, `availability`, `quality_note`, `decoder_version`. Use `CultureInfo.InvariantCulture`, fixed `LF` UTF-8-no-BOM, proper RFC-4180 quoting, spreadsheet formula-injection neutralization (prefixing untrusted text starting with `=`, `+`, `-`, `@`, `\t`, `\r`), and staged temp-directory + atomic publish (do not overwrite silently; interrupted exports must not look complete). Pair with an external export manifest recording format version, limitations, and digests.
- **Future bounded import (Track B, post-v0.1):** Treat imported CSV/logs/scope exports as untrusted input with explicit limits on file size, record count, field length, nesting, processing time, and decompression expansion. Prevent path traversal and symlink/reparse-point escapes. Never claim imported decoded values contain raw bus frames; keep real physical imports outside Git.
