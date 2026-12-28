# 05 · Evidence storage and replay

At `418c8d2`, the recording design has a credible transactional boundary. **A strict inspection accepted damaged evidence.** The writer protects against interrupted application writes. A later inspector assumes some of those guarantees still hold. These are different failure models. See [verification](10_TESTING_AND_VERIFICATION_REPORT.md) for the executed S1 experiment. S2 and S3 reproductions are proposed. No physical durability tests were performed.

Paths below use S = `src/OpenVehicleLab.Storage.Sqlite/`, C = `src/OpenVehicleLab.Core/`, T = `tests/OpenVehicleLab.Storage.Tests/`. Compare [evidence §§4–9](../contracts/EVIDENCE.md) and [canonical §§1–7](../contracts/CANONICAL.md).

## Current recording lifecycle

```mermaid
flowchart TD
  A[Single source descriptor and session options] --> B[Workspace ID and exclusive session lock]
  B --> C[Dedicated thread initializes Created / Incomplete]
  C --> D[Recording]
  D --> E[Enumerate segment announcements and observations]
  E --> F[Validate segment and payload / assign append index]
  F --> G[Bounded ingress waits for capacity]
  G --> H[Batch and await SQLite receipt]
  H --> I[Update confirmed progress and account loss]
  I --> E
  E -->|EOF or cancellation or failure| J[Dispose enumerator / close ingress]
  H -->|writer fault| K[Cancel intake and wake blocked producer]
  K --> J
  J --> L{Drained within deadline?}
  L -->|yes| M[Evaluate capture scope and persist terminal facts]
  L -->|no| N[Unconfirmed tail / skip competing finalization]
  M --> O[Worker exit releases lock]
  N --> O
```

* S/WorkspacePaths.cs:21–68 restricts IDs to 1–64 ASCII letters, digits, hyphen or underscore. A workspace contains `sessions/<id>/session.ovl.sqlite` and `session.lock`. S/SessionLock.cs:20–40 and S/SqliteSessionStore.cs:20–86 coordinate application writers. This is a cooperative local workspace. Lexical path checks alone cannot establish trust in linked directories, external editors or file provenance. Different sessions can record independently and compete for disk.
* C/Recording/RecordingCoordinator.cs:29–177,183–249,592–710 maps events to immutable records. Registration records the preceding append position. A repeated identical segment need not produce another row. Conflicting definitions and undeclared segments fail. Optional source sequence survives separately from the contiguous host append index. The coordinator cannot infer source coverage from ordering alone. Sequence gaps, repeats and resets require source-specific semantics and explicit quality evidence. Never compare ticks across boots. A frequency of 1 MHz means 10,000 ticks span 10 ms **within that segment**. Mapping uncertainty is a separate quantity in ns.
* C/Recording/RecordingOptions.cs:10–25,72–83 and BoundedEvidenceIngress.cs:16–55,90–190 combine 2,048 queued items with 8 MiB estimated queued/in-flight bytes, 64 KiB payload cap and 128-byte metadata estimate. An item slot can reopen before its byte reservation is returned. Batch defaults are 256 records, 1 MiB and 100 ms. The consumer also flushes when the channel empties, so sparse sources can pay one transaction per observation. Age is checked during consumption. It cannot guarantee commit latency while storage blocks. These budgets exclude managed object overhead, SQLite caches and concurrent sessions.
* S/DedicatedSqliteSessionWriter.cs:16–68,164–249 owns an unpooled connection, an eight-operation work queue and background thread. Initialization waits synchronously for worker readiness. Disposal joins for five seconds by default. A timeout leaves ownership with the worker until release. Callers must account for synchronous initialization, join and SQLite work even through async interfaces. The coordinator's ten-second default cleanup deadline is not a wall-clock bound on every method of an arbitrary source.

## Current transaction lifecycle

```mermaid
sequenceDiagram
  participant C as Coordinator
  participant W as Writer thread
  participant D as SQLite
  C->>W: Expected previous cursor n, segments, records
  W->>W: Validate state and estimate quota
  W->>D: BEGIN / read persisted cursor
  alt cursor differs or insert fails
    W->>D: Roll back on transaction disposal
    W-->>C: Failure
  else valid
    W->>D: Insert segments then records n+1 through n+k
    W->>D: Update cursor to n+k and COMMIT
    alt acknowledgement delivered
      W-->>C: Receipt with range and count
      C->>C: Check receipt then advance confirmed counters
    else failure after commit
      C->>D: Inspect persisted progress if possible
    end
  end
```

S/SqliteSchema.cs:6–110 defines four STRICT tables. Metadata carries schema 1.0 and OVL-CANON-1. Session holds provenance including unsigned seed as decimal text, settings JSON, creation UTC, lifecycle, outcome, reasons and cursor. Clock segments carry frequency, source, boot, resolution, uncertainty and start boundary. Records hold a foreign key, signed ticks, channel, sequence and nullable columns for sample, bytes or quality. The primary key orders append reads. The additional segment/tick index costs space and insert work but enables time range lookup. STRICT and foreign keys alone do not enforce the discriminated union or loss-state semantics. Application append-only behavior offers no external tamper resistance.

The writer requests WAL, FULL synchronization, foreign keys and 5,000 ms busy timeout, checking the first three. DDL and initial Incomplete row commit together before intake (S/DedicatedSqliteSessionWriter.cs:251–334). Recording transition, batch commits and terminal update are distinct transactions (71–161,347–557,595–689). The quota compares DB + WAL + projected incoming bytes against 256 MiB by default (560–592). Page growth, indexes, sidecars and other sessions prevent treating this as a disk reservation. Keep out-of-space errors distinct from source loss.

For example, cursor 40 plus one raw observation and one gap record commits cursor 42. A receipt must cover 41–42 with count 2. That means one observation and one quality event. A segment-only commit can leave cursor 40 unchanged. A failure before commit preserves 40. A failure between commit and acknowledgement may leave 42, making blind resubmission unsafe. C/Recording/RecordingCoordinator.cs:419–580 separates drain timeout, reconciliation, progress confidence and finalization. A fully durable prefix can still represent an incomplete capture. Normal stopping with a known gap does not restore lost data.

S/SqliteSessionStore.cs:265–425 obtains exclusive ownership before classifying abandonment. Active writers cannot safely be recovered. Already finalized and terminal faulted cases are handled separately. Abandoned sessions retain the cursor and get Faulted/Crashed, Incomplete, UncleanShutdown and UnknownTail. The tail has no defensible count. Inspection alone does not recover. Recovery changes status and cannot reconstruct bytes. Preserve the original and sidecars before any future forensic repair. See F-S2 for the preflight limit.

## Current replay lifecycle

```mermaid
flowchart LR
  A[Session ID] --> B[Read-only terminal snapshot]
  B --> C[Validate versions and cursor count / register clocks]
  C --> D[Keyset pages by append index]
  D --> E[Validate typed record and segment start]
  E --> F[Stream canonical evidence]
  F --> G[Replay summary and optional synthetic interpretation hash]
  F --> H[Diagnostic window and evidence links]
  H --> I[Desktop report]
  F --> J[CSV rows and manifest]
  F --> K[Verify backup against source]
  A --> L[Inspect can also read active session]
```

S/SqliteCommittedEvidenceReader.cs:56–215,253–507 keeps the read transaction and connection until disposal. It checks both versions, terminal state and count in [1,cursor], then reads ordered pages using the previous index. Checks include contiguity, segment start, enum ranges, paired numeric components and bounded raw length before materialization. A raw byte budget can end a page early. A read transaction gives a consistent view while held. Separate opens can observe different commits. Inspection performs several counts plus a quality scan (S/SqliteSessionStore.cs:111–205). Repeated polling on long recordings warrants timing. The materializing path at 218–261 accumulates records. Prefer streaming for full-session operations.

**One observation through two views.** Take a synthetic raw diagnostic response at append 41, segment 2, source sequence 7. The writer preserves format and bytes. The reader recovers these fields without using host UTC as sample time. C/Replay/ReplayEngine.cs:27–117 counts observations and losses, optionally decoding with the chosen synthetic decoder. C/Diagnostics/DiagnosticSessionReplay.cs:45–123,174–286 instead streams records through the evidence hasher, selects diagnostic envelopes or imported sample windows and supplies investigation links. The latter is called by `src/OpenVehicleLab.Desktop/DesktopSessionService.cs:61–78`. A bounded view can omit 41 while the full digest still includes it. Check partial-analysis warnings, decoder errors and capture completeness separately. A CSV-reported sample carries availability and validity with optional scaled integer value. It cannot establish original ECU bytes. The storage kind named SyntheticSample is insufficient to identify origin.

C/Canonical/CanonicalEvidenceStreamHasher.cs:31–191,247–342,420–437 serializes provenance, ordered clocks, count, append-ordered tagged records and terminal outcome, completeness and sorted reasons. Length prefixes and presence tags separate absent from empty and numeric zero. A mantissa of 123 with exponent −1 represents 12.3 in the stored unit. Session ID, wall time and file layout are excluded. The interpretation hash binds decoder identity and derived entries to evidence. Artifact SHA-256 covers published bytes. Two reruns can share evidence and differ in ID and file checksum. A fresh digest computed after a valid-looking edit cannot prove authenticity without an independently retained trusted comparison.

C/Export/CsvEvidenceExporter.cs:77–224 hashes while writing staged rows and publishes with a manifest by directory move. CSV is a projection. S/SqliteSnapshotExporter.cs:40–175 rejects alias and overwrite, hashes source, backs up through another connection, requests DELETE journaling, reopens and compares metadata and evidence digest, hashes the artifact and moves the staged file. Different connections assume stable terminal input. Digest comparison cannot detect changes confined to excluded fields. Staging cleanup is best effort. Preserve private workspace permissions and review artifacts before sharing.

## Findings and proposed reproductions

### F-S1 · Strict inspection trusts a stale completeness flag

**Executed confirmation.** With the synthetic obd-diagnostic-demo, strict inspection initially exited 0. Deleting append index 2 on a disposable copy reduced 15 rows to 14. Strict inspection still returned Complete and exit 0 with cursor 15 and observations 14. Replay with digest and decoder v2 exited 6 on the mismatch.

**High · confirmed by code · high confidence · P0 · medium complexity.** S/SqliteSessionStore.cs:111–205 (`InspectAsync`) counts observation and quality kinds but never reconciles the total with the cursor. `src/OpenVehicleLab.Cli/Commands/InspectCommand.cs:88–121` gates strict success on that stored flag. Expected a damaged prefix to fail strict inspection. On a disposable complete synthetic copy with cursor 3, remove only record 2 using a fixture transaction. Strict inspect can return 0 with two records and cursor 3. Replay rejects the same input at S/SqliteCommittedEvidenceReader.cs:141–151. A stale Complete plus known gap is another contradiction guarded by the canonical hasher during replay. Users or scripts may accept incomplete diagnostic history. This indirectly undermines safety judgments without issuing commands. [S1](tasks/S1.md) adds shared checks and parity tests. Full replay on every active poll would discard live inspection and increase cost. No prerequisite.

### F-S2 · Recovery can mutate an unsupported recording

**High · confirmed by code · high confidence · P1 · small complexity.** S/SqliteSessionStore.cs:300–365,375–441,487–549 (`RecoverAsync`, `VerifySupportedSchema`, `ReadSessionRow`) checks metadata schema alone before switching to write mode. Expected unsupported data to remain untouched. Create a synthetic abandoned Recording row with metadata schema 1.0, set only canonical_version to a future value, release ownership and invoke recovery. The preflight accepts it and can commit Crashed/Incomplete. Replay rejects that version at S/SqliteCommittedEvidenceReader.cs:87–121. Repeat with mismatched session schema. This can overwrite lifecycle facts under unknown semantics and impede investigation. Safety effect is indirect through provenance. [S2](tasks/S2.md) extends S1 validation before mutation. Automatic migration is unjustified without a specified format.

### F-S3 · Atomic replacement still loses concurrent edits

**Medium · confirmed by interleaving · high confidence · P1 · medium complexity.** C/Diagnostics/LocalVehicleHistoryStore.cs:32–46,61–116 (`Upsert/Delete`), C/Diagnostics/LocalGuidedInvestigationStore.cs:71–98,114–125 (`Save`) and `src/OpenVehicleLab.Desktop/LocalResearchNoteStore.cs:46–80` (`SaveNote/DeleteNote`) reload arrays and replace whole files. Let A and B load the same empty list, then publish A followed by B with different keys. Both can succeed while only B remains. Overlapping staging can also collide. Expected both edits to survive. Missing maintenance facts or repeated revisions can skew later investigations. SQLite evidence remains intact and no physical action follows. [S3](tasks/S3.md) serializes mutations across processes. Unique temp names alone leave the stale-read problem. No dependency.

These stores are per-user mutable context outside SQLite. History and notes retain 500 entries each, investigations 200. Front insertion and tail trimming can evict older context. (Update 2026-12-25: a full history now refuses a new entry and drops nothing.) Write caps do not bound reads before deserialization. Investigation lookup uses normalized fault, ECU, session and profile. A matching name cannot authenticate a session across workspaces. Treat associations as unverified until resolved against original evidence. There is no cross-file atomic commit, automatic private-data erasure guarantee or schema migration plan here. Keep retention and future format changes explicit owner decisions. For future SQLite evolution preserve the original, write a new version separately and verify a declared mapping against old-reader fixtures before publication. No migration is required for S1–S3.

## Verification map and unresolved limits

| Existing evidence under T | What it probes | What remains |
|---|---|---|
| SqliteTransactionAndSchemaTests.cs:38–398 | WAL, unsigned seeds, rollback, ambiguous commit, quota, FK, bad schema and paths | S1 contradiction matrix and S2 version combinations |
| CrashRecoveryAndOwnershipTests.cs:107–224 and LifecycleReliabilityRegressionTests.cs:32–258 | Killed child, writer exclusion, active lock, late worker, timeout, finite counts | Process termination differs from power loss. Check actual run selection in report 10 |
| RecordingCoordinatorTests.cs:19–209 and ReviewEdgeCaseTests.cs:21–173 | Zero vs absence, reset, pressure, cancellation, duplicates, oversize | Noncooperative sources and simultaneous disk exhaustion |
| ReplayAndExportTests.cs:28–506 and DurableDiagnosticReplayTests.cs:35–372 | Decoder changes, culture, missing index, export collision, windows, imported samples and diagnostics | Independent comparison after valid-looking edit, large repeated scans, concurrent JSON writes |

For scalability experiments vary payload sizes and gap density at fixed counts, capture committed cursor over monotonic elapsed time, p95 receipt latency, DB plus WAL peak, peak managed memory and replay digest. Repeat with one long reader and two independent recorders on isolated synthetic workspaces. Separate cold and warm runs. No index change or throughput guarantee follows from source review alone. See [performance](04_ACQUISITION_REALTIME_AND_PERFORMANCE.md).
