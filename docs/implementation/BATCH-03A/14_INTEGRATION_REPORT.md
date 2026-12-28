# 14 · Integration Report

Integration branch: `codex/batch-03a-integration` (base `e5af2ae`). No merge into `main`, no push, no PR.

## 1. Merge sequence (all `--no-ff`, no textual conflicts)

| Order | Branch | Tip merged | Result |
|---|---|---|---|
| 1 | `codex/batch-03a-test-reproducibility` | `c1858b4` | clean |
| 2 | `codex/batch-03a-sqlite-integrity` | `3bd30ec` | clean |
| 3 | `codex/batch-03a-resource-correctness` | `537393f` | clean |
| 4 | `codex/batch-03a-import-time-semantics` | `559c984` | clean |
| 5 | `codex/batch-03a-security-readiness` | `c0587a7` | clean |
| 6 | `codex/batch-03a-rt1-readiness` | `58e9c90` | clean |

A clean textual merge was **not** treated as evidence of correctness: the merged tree was built and fully verified (`15_FULL_VERIFICATION_REPORT.md`) and then attacked by an independent-agent reviewer (`13_CROSS_AGENT_REVIEW.md`).

## 2. Interaction checks performed
- No package, props, lock-file or `global.json` change on any branch (reviewer-confirmed diff check).
- File ownership held: no two branches touched the same source file. Shared contracts (`ClockSegment`, OVL-CANON-1/INTERP-1, `SqliteSchema.cs`) untouched.
- F-DG1 (`import-no-time` segment) × F-S4 (stricter inspection): reviewer verified interleaved timed and no-time segments persist, inspect and replay correctly through SQLite.
- F-DG2 (catalog split) × chart: **interaction defect found** (R-004) — fixed in integration.
- F-S4 SQL predicates × reader enforcement: reviewer confirmed they match.
- F-C1 unit contract × canonical bytes: unchanged OVL-CANON-1 bytes; no production path feeds `%` into `SampleMeasurement`.

## 3. Changes made by the lead during integration (post-review)

| Commit | Change | Origin | Regression test (fails without fix?) |
|---|---|---|---|
| `39e30f3` | `CsvSignalMapper.TryParseTimestamp`: replace lenient `TimeOnly.TryParse` with strict exact time-only formats so ISO `T` timestamps keep their date | R-001 (**High, blocker**) | `CsvIsoTimestampRegressionTests` — 4 of 10 cases fail without fix |
| `e0895ba` | `SignalChartProjection.GatherImportedSamples` uses `DiagnosticSensorCatalogBuilder.MatchesImportedRow` | R-004 (Medium) | `ChartUnitSeparationTests` — fails without fix |
| `2b46681` | `AtomicLockedJsonFile`: bounded retry (≤10 attempts, ≈450 ms) around the final rename | R-002 (Medium; pre-existing Batch 02 defect) | `AtomicMoveRetryTests` — 1 of 2 fails without fix |

R-001 was a regression **introduced by this batch's own F-DG1 work** and missed by its author's tests and by the differential against repo fixtures (which contain no ISO-`T`-without-offset input). It is the clearest lesson of the batch (see `18_EDUCATIONAL_ENGINEERING_GUIDE.md`). The three fixes have **not** been re-reviewed by an independent agent; they were verified only by their own failing-then-passing tests and the full integrated run.

## 4. Not integrated / deferred
R-003 (lock fairness), R-005..R-009, other SignalId-only consumers, all owner decisions (see 17). Agent 2 did not produce a `workstreams/agent2-*.md` file; its report is `05_...`. Agent 4's report is `07_...`.

## 5. Contract and schema changes
**None.** No change to ClockSegment, evidence formats, schema, canonical bytes or interpretation.
