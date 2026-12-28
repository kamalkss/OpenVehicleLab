# Batch 03A - Agent 1 - SQLite evidence integrity (F-S4)

Branch `codex/batch-03a-sqlite-integrity`. Baseline `e5af2ae`. Fix commit `2c40e2d`; this report is committed after it (see `git log`).
Safety: software-only, synthetic raw-SQL fixtures, no hardware, no external services.

## 1. Finding reconciliation

| Item | Original claim (audit 08 / 11) | Reproduced? | Precise finding | Root cause | Fix | Tests | Status |
|---|---|---|---|---|---|---|---|
| F-S4 | `InspectAsync` skips kind=1 truth table and kind=2 blob bounds that `ReadRecordsAsync` checks | **Yes, and wider than claimed** | Inspect validated: append contiguity, segment registration/boundary, `typeof(ticks/segment_id/append_index/kind)`, kind domain, full QualityEvent payload. It validated NOTHING in `signal_id, availability, validity, unit, mantissa, scale_exponent, format_id, raw_bytes` for kind 1/2 (not only the truth table and length: identifiers, enum domains, exponent range, NULLs, wrong storage classes all passed). | `ValidateAndSummarizeCommittedRecords` scanned only `kind` for non-quality rows; payload invariants lived solely in the object constructors (`SampleMeasurement`, `FixedPointValue`, `OwnedBytes`) invoked lazily by `ReadRecordsAsync`. | Extend the same shared validator (used by Inspect, recovery preflight, `OpenTerminalSnapshot`). | `SqliteInspectionParityTests` (53) | Fixed |
| F-S4a (new) | - | Yes | Silent coercion: for non-STRICT/foreign files `ReadRecordsAsync` accepted TEXT mantissa/exponent (read as 0), REAL mantissa, BLOB `signal_id`/`format_id` (coerced to string) and hashed the coerced value. | Microsoft.Data.Sqlite `GetInt64/GetString` coerce by storage class. | Validator rejects wrong storage classes, so the open-snapshot gate protects replay/hash too. | cases `mantissa-text/-real`, `exponent-text`, `signal-blob`, `format-blob` | Fixed |
| F-S4b (new) | - | Yes | Replay leaked raw `OverflowException` (availability/validity > Int32) and `InvalidCastException` (TEXT/INTEGER `raw_bytes`) instead of `InvalidDataException` (CLI exit 6 contract). | Reader catches only `SqliteException`/`ArgumentException`. | Not reachable any more: rejected at snapshot open as `InvalidDataException`. Reader catch list left untouched (defence-in-depth idea listed below). | `availability-over-int32`, `validity-over-int32`, `raw-bytes-text/-integer` | Fixed via gate |

## 2. Investigation answers

* **Which malformed records passed Inspect?** All 46 corruption cases (37 expressible in STRICT tables, 9 wrong-storage-class) listed in `SqliteInspectionParityTests` (before fix: 49 of 53 tests failed; the 4 passes are the valid-boundary, excess-tail, pre-cancel and concurrent-recording controls). Examples: Valid sample without value, Missing sample with value, partial mantissa/exponent, exponent 19/-19, availability 0/5/NULL/over-Int32, Unsupported+Valid, NULL/empty/space/non-ASCII/129-byte/NUL/invalid-UTF-8 identifiers, NULL `format_id`/`raw_bytes`, 65 537-byte and 32 MiB blobs.
* **Who rejected them?** `ReadRecordsAsync` (and therefore `ReplayEngine`, canonical hashing, CLI `replay --digest`) via constructors, as `InvalidDataException` (some as raw Overflow/InvalidCast, see F-S4b). Recovery preflight, terminal-snapshot open, CLI `inspect`, Desktop (`InspectAsync`) accepted them. Quality-event validation was already in the validator and consistent.
* **Intentional?** No evidence. Doc comments describe the validator as enforcing "identical integrity and completeness invariants"; Batch 02 explicitly listed this as residual (audit 08, F-S4). It is an omission, not a design decision.
* **Structural vs semantic.** Everything added is per-record *invariant* checking (shape, domain, relationship between columns of one row). Cross-record semantics (timestamp monotonicity, sequence gaps) are not enforced by any consumer and are not added.
* **Large payloads.** No payload is read: raw length via SQL `length(raw_bytes)` + `typeof`, never `GetValue`. Test `OversizedBlobIsRejectedWithoutMaterializingItInManagedMemory`: 32 MiB blob rejected with < 4 MiB managed allocation.
* **Valid historical sessions rejected?** No: every writer-produced session in the existing 137 tests plus boundary-valid raw fixtures (65 536 B and empty blob, exponent +/-18, 128-byte identifiers, null unit, mantissa Int64.MinValue, Unknown availability + Valid, Timeout without value) still pass both paths. A pre-existing session with out-of-spec content (e.g. a 129-byte identifier) would now be rejected by Inspect - but it was already rejected by replay/hash, so it was never replayable evidence.
* **Inspection vs deep verification, explicit scope.** After the fix inspection and deep verification agree on every per-record column invariant (differential tests assert both outcomes per case). The remaining legitimate difference: Inspect does **not** recompute the OVL-CANON-1 digest, so it cannot detect a *valid-shaped but altered* value (e.g. mantissa 12345 -> 12346). `ValidateAndSummarizeCommittedRecords` now carries an XML doc saying exactly this; only `ReplayEngine` produces the digest. No new API surface was added (minimalism); Inspect output must not be described as tamper-evidence.

## 3. Concepts (what / why / before / after)

**Validation at the storage boundary vs at the object boundary.** Invariants (identifier charset, Valid-needs-value) existed only inside constructors, so any consumer that did not construct the objects skipped them. Fix: the shared validator now enforces the same rules before any consumer reads rows. Risk if skipped: a summary UI says "Complete, N records" for evidence that cannot be replayed or hashed.

**SQLite storage classes and coercion.** SQLite is dynamically typed per value; `STRICT` tables stop wrong types at write time, but older/foreign/tampered files need not be strict, and readers coerce (`'abc'` -> 0). `typeof()` checks make the gate independent of table strictness.

**SQL three-valued logic.** `NULL != 1` is NULL, and a `SUM(CASE WHEN NULL ...)` silently counts nothing, i.e. "NULL = valid". Mitigation chosen: guard every column by `typeof(col) != 'expected'` *before* comparisons, so NULL short-circuits to TRUE (invalid). `COALESCE(...,1)` is the obvious alternative but measured 2.4x slower (it forces boolean materialization). The ordering requirement is documented on `PayloadColumnPredicates` and pinned by NULL cases for every column.

**Identifier rules: one definition.** Charset/length/whitespace are checked per DISTINCT value through `SampleMeasurement`/`OwnedBytes.CopyFrom` constructors (the exact code replay uses), not re-implemented in SQL. Includes NUL and invalid UTF-8 (decoded to U+FFFD, rejected like the reader does). Untrusted values are not echoed in messages.

**Complexity.** One extra column read per row in the existing aggregate scan: O(rows), O(1) memory; two `SELECT DISTINCT` scans O(rows) time, O(distinct) memory (adversarial all-distinct file = O(rows) transient strings, bounded by DB size and streamed, not retained).

### Design alternatives measured (25 000 rows, 30% samples, aggregate step only, in-process interleaved, `SqliteInspectionParityBenchmarkTests`)

| Design | 8 B raw payloads p50 | 4 KiB raw payloads p50 | Allocation | Verdict |
|---|---|---|---|---|
| Old aggregate (no payload checks) | ~9-10 ms | ~27 ms | 2 KB | baseline |
| A. All-SQL incl. `GLOB` identifier check per row (audit's suggestion) | ~38 ms (4x) | ~58 ms | 4 KB | rejected: GLOB decodes UTF-8 per char, ~30 ms/25k rows |
| B. Managed per-row scan reusing Core constructors | ~21-27 ms | ~37-53 ms | **2.3 MB** | rejected as fused implementation: my fused, type-checked version measured ~50 ms (GetFieldType/GetString overhead) and allocates ~100 B/row |
| **C. SQL shape/domain/truth-table + DISTINCT identifier scans (chosen)** | **~25-29 ms (2.6x)** | ~81 ms (3.0x) | 5.6 KB | chosen: single definition of identifier rules, near-zero allocation |

## 4. Resource measurements

Existing `InspectionThroughputBenchmarkTests` (Explicit), full `InspectAsync`, same machine, before/after assemblies run alternately 6 times each, concurrent agent builds present (noisy; Debug-free Release, .NET 10.0.16, 8 CPUs, Windows 11):

| session | records | before p50 median (min-max) | after p50 median (min-max) | ratio | alloc before -> after (B/call) |
|---|---|---|---|---|---|
| bench-warmup | 15 | 3.3 (3.0-4.2) | 4.2 (3.1-4.5) | 1.27x | 17 384 -> 23 122 |
| bench-warmup-5m | 450 | 4.1 (3.3-5.6) | 4.2 (3.9-5.2) | 1.02x | 17 410 -> 23 123 |
| bench-5k-noq | 5 000 | 7.0 (6.6-9.1) | 9.5 (8.5-11.5) | 1.36x | 17 213 -> 22 663 |
| bench-5k-qual | 5 000 | 7.8 (7.1-9.3) | 10.7 (9.5-11.8) | 1.37x | 43 114 -> 48 606 |
| bench-25k-noq | 25 000 | 23.0 (21.6-27.0) | 35.6 (35.1-40.1) | **1.55x** | 17 144 -> 22 624 |

Whole-inspection stays under the audit's 2x budget on this workload (8-byte raw payloads, all kind 2). Allocation +5.5 KB constant. p95 (n=50 per run, median of 6 runs): 25k 31.4 -> 51.2 ms.
Caveats, stated honestly: (1) the aggregate step alone is 2.6-3.0x slower; the whole-call ratio is lower only because open/metadata/Q1 are fixed costs. (2) With 4 KiB payloads the added DISTINCT scans each walk the table leaf pages, so the aggregate step is ~3.0x (+54 ms at 25k rows); whole-`InspectAsync` for that shape was **not** measured end to end and could approach or exceed 2x. (3) Cold-cache (first open after reboot) was not measured. (4) Peak memory not measured; no payload bytes are materialized by design (verified by allocation assertion, not by process peak). Integrity was not weakened to obtain these numbers.

## 5. Testing method

`RawSqliteEvidenceFixture` hand-writes the schema DDL and rows with raw SQL (not `SqliteSchema`, not the writer). Each corruption is applied to a fresh DB; the test asserts (a) deep path (`OpenTerminalSnapshot` + `ReplayEngine`) rejects with `InvalidDataException` (establishing the case is truly malformed, independent of the code under change), (b) `InspectAsync` rejects with `InvalidDataException`, (c) DB bytes unchanged (SHA-256) and no `-wal` created. Additional: boundary-valid controls, partial recording (Recording state, cursor 4) valid then corrupt, excess-tail row, corruption existing only in an un-checkpointed WAL while an older WAL reader holds a snapshot, pre-cancelled token, 32 MiB blob without materialization, inspection concurrent with a writer committing batches (every snapshot internally consistent).

Before the fix (validator reverted, same tests): `Failed: 49, Passed: 4, Total: 53`. After: `Failed: 0, Passed: 53`. Representative before-fix output: `[signal-null] InspectAsync accepted a row that deep verification rejects.`; `[availability-over-int32] deep verification failed with OverflowException`; `[mantissa-text] deep verification unexpectedly accepted the corrupt row.`

## 6. Commands and results

* `dotnet build tests/OpenVehicleLab.Storage.Tests -c Release` -> 0 errors (analyzers are errors in this repo; two CA fixes needed during development).
* `dotnet test tests/OpenVehicleLab.Storage.Tests -c Release --filter FullyQualifiedName~SqliteInspectionParityTests` -> before fix 49 failed/4 passed; after 0 failed/53 passed.
* `dotnet test tests/OpenVehicleLab.Storage.Tests -c Release` (full project) -> `Passed! Failed: 0, Passed: 190, Skipped: 0, Total: 190` (137 pre-existing + 53 new; Explicit benchmarks excluded).
* `dotnet test tests/OpenVehicleLab.Desktop.Tests -c Release` -> 81 passed, 0 failed.
* Benchmarks (Explicit): `--filter FullyQualifiedName~InspectionThroughputBenchmarkTests` on separately built before/after assemblies; `--filter FullyQualifiedName~SqliteInspectionParityBenchmarkTests`.

## 7. Failure modes / residual risk

* Kept in lock-step by tests, not by construction: the SQL predicate (enum domain 1-4 / 1-5, exponent +/-18, 65 536). If `CapabilityAvailability`/`SampleValidity`/`EvidenceLimits` change, update `PayloadColumnPredicates`; differential tests will fail for new enum members only if cases are added. Mitigation idea (Core owner): expose the enum max values or a public identifier validator.
* Foreign columns (e.g. `raw_bytes` populated on a kind=1 row) are ignored by every consumer and by the canonical form; deliberately **not** rejected (documented, pinned by a "valid" control). A tampered file can hide inert bytes there.
* `channel` on kind 1/2 rows is validated by no consumer (QualityEvent channel is validated). Writer-contract question, not an inspect/replay disagreement.
* Cancellation is only observed before the read starts (`InspectAsync` is synchronous inside); a very large inspection cannot be cancelled mid-flight. Pre-existing, unchanged.
* The oracle `IndependentStorageIntegrityOracle` (existing test helper) also does not check kind 1/2 payload columns; I did not edit it (existing file). The new tests use the deep path as independent oracle instead.

## 8. Coordination requests

* Agent 4 / `DedicatedSqliteSessionWriter.cs`: none required; writer output already satisfies all new checks (all 137 existing writer-based tests pass).
* `SqliteSchema.cs` (shared): none. Optional: a `CHECK` on `records` for kind 1/2 columns would give write-time enforcement for new files (does not help existing files) - owner decision.
* Core owner: optionally make `DomainValidation.TryValidateIdentifier` public so storage need not use constructors as validators.

## 9. What to study next

SQLite type affinity vs `STRICT` and `typeof()`; SQL three-valued logic and short-circuit evaluation in the VDBE; the cost model of table scans over overflow pages (why 4 KiB payloads change the ranking of designs); differential testing (two independent paths must agree on accept/reject); validating at trust boundaries.

## 10. Privacy review

Fixtures are synthetic (`engine.rpm`, `raw-v1`). No host paths, VINs, plates or captures committed; benchmark scratch outputs were kept outside the repository.
