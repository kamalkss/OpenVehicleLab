# Batch 03A / Agent 4 - Resource bounds, diagnostic robustness, remaining correctness

Baseline: `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5` (main, PR #35). Branch `codex/batch-03a-resource-correctness`. Ending commit: see the final `git log` line of the hand-back report (this file is committed last, so it cannot name its own hash).
Software-only: no serial port, no vehicle, no firmware touched. All fixtures synthetic (the "VIN" `1HGCM82633A004352` is a well-known fake shape, not a real vehicle).

## 1. Finding reconciliation

| ID | Original claim | Reproduced? | Root cause | Fix | Tests | Status |
|---|---|---|---|---|---|---|
| F-C1 | `SampleMeasurement` rejects `%`, CSV uses `pct`, OBD uses `%` | Partly. The rejection is real. No path actually feeds `%` into `SampleMeasurement` (CSV is normalized, storage reads back `pct`). Only the error message was unhelpful. Every `ObdPidCatalog` unit already normalizes to a legal persisted unit. | Two vocabularies by design: persisted unit = identifier (`[A-Za-z0-9._:/-]`, part of OVL-CANON-1 bytes); display/decoded unit may be `%`. The contract was undocumented. | Documented the contract on `SampleMeasurement`; `%` now throws an error naming `pct`. Identifier alphabet and canonical bytes untouched. | `UnitContractTests` (7 cases) | Resolved by contract + message. Documented, not unified. |
| F-DG2 | CSV `ImportedMeasurements` merged by `SignalId` alone | Yes (3 failing tests on baseline: units, channels, null-vs-named unit). | `GroupBy(m => m.SignalId)`. | Group by `(SignalId, Channel, Unit)`; `BuildHistory` matches a row by the same key via `MatchesImportedRow`. | `ResourceImportedMeasurementGroupingTests` (4) | Resolved in builder/history. **Chart projection still merges (coordination request 1).** |
| F-DG3 | Redaction skips `C:/...` and punctuation-wrapped VINs | Yes (27 failing cases on baseline, incl. `(VIN)`, `VIN:...`, `../x`, `~/x`, `file:///C:/`). | Redaction unit = whitespace token, trimmed only of `" ' , ;`; drive check hard-coded to `\`; POSIX allow-list of 7 prefixes; VIN test = whole-token length 17. | Path start recognised at token start or after a lead-in delimiter (`= : ( " ' [ { < , ;`): drive with either slash, `~/ ./ ../`, absolute POSIX `/letter`, `file:`; any token containing `\` is a path. VIN: scan maximal ASCII alphanumeric runs for a 17-char VIN-shaped run (plus glued `VIN` prefix). | `RedactionAdversarialTests` (49 cases incl. seeded 5 000-input fuzz with an independent regex oracle, negatives, idempotence, URL check) | Resolved with documented residuals (section 4). |
| F-R1 | Ticks sampled pre-query, `ObservedUtc` post-reply | Yes. Baseline numbers: 400 ms delayed reply -> tick 17 282 us vs callback 480 669 us; 300 ms timeout -> tick 349 us vs callback 307 764 us. | Tick read before `await ExecuteApprovedCommandAsync`. | Sample the tick right after the await returns, beside `ObservedUtc`; computed from `Stopwatch.Elapsed.Ticks / 10` (no `ElapsedTicks * 1_000_000` overflow). | `ResourceElmTimingTests` (2) | Resolved for this defect only (section 3). |
| F-R2 | Quota omits ClockSegment strings, `-shm`, B-tree/index overhead | Yes, quantified (section 5). Test: batch with 240 B of segment strings and a 0 estimate passed a quota 300 B above real on-disk size on baseline. | Writer's own estimate counted only payload/sample strings; `-shm` ignored. | Writer estimate now includes segment strings + 64 B/segment, channel + format-id strings, 96 B/row; `-shm` added to the on-disk total. No arbitrary reserve. Constant slack documented and tested. | `ResourceQuotaMeasurementTests` (3 + 1 explicit harness) | Resolved (accounting); page/WAL slack remains by design, bounded, documented. |
| F-FW2 | `AggregateException` handler prints only the wrapper message | **Partly inaccurate.** On .NET 10 `AggregateException.Message` already lists direct inner messages. Real gaps: wrapped causes (cleanup errors wrap the transport error as `InnerException`), nested aggregates, no length bound. | Handler printed `ex.Message`. | `AcquireCommand.DescribeFailure`: wrapper + flattened causes, each with its `<-` cause chain; <=8 causes, depth 4, 2 000 chars; no stack traces. | `ResourceAcquireFailureDescriptionTests` (6) | Resolved. `RunAsync` itself is untestable without a port (never opened); formatter tested directly. Firmware untouched. |

## 2. Concepts

**Persisted vs display units (F-C1).** Canonical evidence hashes the unit string. Allowing `%` would widen an identifier alphabet shared by SignalId/Channel/etc. and make two spellings of one unit hash differently. Alternatives: (a) allow `%` only for units - a one-off exception in a shared validator; (b) rename the catalog's `%` to `pct` - changes decoded display and exports; (c) keep both and document the bridge (chosen; `NormalizeUnit` and `SessionSignalComparer` already bridge). Study: why hash inputs must be single-spelling (canonicalization).

**Grouping keys (F-DG2).** A group key must contain every field whose difference makes a merge a lie: min/max over 20 degC and 185 degF is meaningless. Rows expose only display forms of Unit/Channel, so history matching re-derives the display key with the same function the builder used (`ImportedParameterDisplay`). Alternative: add a `Channel` field to `DiagnosticSensorCatalogRow` (cleaner, but a public positional-record change in a file I do not own). Not fixed here: min/max ordering still goes through `double` (`ToDouble`) which loses exactness above 2^53; unreachable for automotive values, display is 5 decimals. Noted, not changed.

**Redaction as a whitelist-of-shapes problem (F-DG3).** Token-level heuristics are cheap (O(n), no regex, no backtracking) but must be adversarially tested: wrapping punctuation, label prefixes, alternate separators. Alternative: one regex over the whole string (handles more shapes, harder to bound and review). Rule of thumb used: a backslash never occurs in ordinary diagnostic text, so any token containing one is a path; this also redacts the tail of `C:\Users\Jane Doe\x` (`Doe\x`).

**Timestamp semantics (F-R1).** Choice: a sample is stamped when the reply (or timeout) is *received*. Alternative: stamp request dispatch and also record latency (truthful about both ends, but needs a model change in `ClockTimestamp`/envelope = RT1 scope). Receipt time matches `ObservedUtc`, is what the value "was observed" means, and keeps ticks monotonic (exchanges are strictly sequential, one in flight). For a timeout the tick is the timeout instant, not the dispatch instant. Remaining (left for RT1): ticks still exclude the write/serialization time and the stamp is taken a few microseconds after `ObservedUtc` (separate clocks); discovery events still use tick 0; segment clock starts at first `MoveNext`.

**Soft quota and SQLite files (F-R2).** WAL mode appends whole 4 KiB pages (plus 24 B frame header) per commit; a checkpoint copies them into the main file but SQLite does not truncate the WAL, so `db + wal` is the real footprint. `-shm` is a 32 KiB index. The quota is checked *before* a batch against actual file sizes, so the only unpredicted growth is one batch. Alternatives: (a) predict page-exact growth - needs SQLite internals, brittle; (b) add a fixed reserve - an arbitrary number that either breaks small quotas or is too small for the checkpoint jump; (c) fix accounting of what is knowable + document the constant slack (chosen). `journal_size_limit`/`wal_autocheckpoint` tuning would shrink the slack but changes durability/performance settings in the schema file I do not own.

**Compound failures (F-FW2).** Cleanup code wraps the real cause (`new InvalidOperationException("Closing ...", ex)`), so flattening aggregates is not enough; walk `InnerException` too, with count/depth/length bounds so a hostile or pathological failure cannot flood stderr.

## 3. Measurements (this machine; noisy, other agents building concurrently)

Harness: `ResourceQuotaMeasurementTests.QuotaAccountingMeasurement` (`[Explicit]`, run with `--filter "Name~QuotaAccountingMeasurement"`). Raw payload records through the real `DedicatedSqliteSessionWriter`, estimate = coordinator formula (128 B per record/segment + payload). Single run, release build, 4 KiB pages.

| Case | logical est. total | actual db+wal | worst single-batch overshoot |
|---|---|---|---|
| 300 x 1 rec x 8 B | 40 928 | 3 790 408 | 24 584 B |
| 300 x 1 rec x 64 B | 57 728 | 3 823 368 | 24 528 B |
| 100 x 16 rec x 64 B | 307 328 | 2 027 048 | 38 128 B |
| 20 x 256 rec x 64 B | 983 168 | 1 343 128 | 20 888 B |
| 200 x 1 rec x 1 KiB | 230 528 | 3 065 288 | 23 568 B |
| 30 x 32 rec x 4 KiB | 4 055 168 | 7 938 008 (db 3.73 MB + wal 4.21 MB) | 3 756 992 B (checkpoint) |
| 50 x 1 rec x 60 KiB | 3 078 528 | 3 988 168 | 24 952 B |
| 2 000 x 1 rec x 1 KiB | 2 304 128 | 6 774 336 (db 2.64 MB + wal 4.14 MB) | 420 856 B |
| 5 batches, 250 B segment strings | 808 | 107 128 | 16 216 B |

Reading: (1) per-commit page amplification is ~5-10 pages (<= ~40 KiB observed) regardless of batch size; (2) the WAL plateaus at ~4.1-4.2 MiB (1000-page auto-checkpoint) and does not keep growing (`WalAndShmSlackStayBoundedRegardlessOfBatchCount` asserts < 5 MiB over 1 500 commits); (3) a checkpoint can add up to ~one WAL worth (~4 MiB) to the main file in one commit; (4) steady-state main file was ~1.14x the logical estimate for 1 KiB rows (page fill + index). Therefore: **quota overshoot is bounded by roughly 4.2 MiB WAL + 32 KiB shm + one batch, independent of session length** (1.6 % of the 256 MiB default). Operators setting quotas below ~8 MiB should expect this slack to dominate. Quota rejection stays clean (`IOException`, no partial commit; existing tests pass).

F-R1 numbers (pre -> post): reply-latency case callback-minus-tick 463 387 us -> test bound < 200 000 us and tick >= 400 000 us; timeout case 307 415 us -> < 150 000 us and tick >= 250 000 us. Pass/fail thresholds are loose on purpose (scheduling noise); they are not benchmarks. No throughput benchmark was run for F-R1/F-DG3/F-FW2 (no hot path touched; SanitizeText is single-pass O(n)).

## 4. Residual limitations (documented, not fixed)

- Redaction: a path with spaces keeps the leading space-separated words (`C:\Users\Jane Doe\x` -> the word `Jane` survives; `Doe\x` is redacted). Unprefixed relative forward-slash paths (`captures/run1/x.csv`) are indistinguishable from `UK/EU`-style text and are not redacted. VINs split by spaces/hyphens, glued into longer runs (other than a `VIN` prefix), or written with non-ASCII look-alike characters are not detected. Redaction is best-effort privacy hygiene on a user-edited query, not a security boundary; links are only ever opened by explicit user action and validated HTTPS.
- Query length is unbounded (adjacent, not changed): a huge edited query becomes a huge DuckDuckGo URL. A cap would be a UI decision (MainWindow is not mine).
- F-DG2: two CSV channels with identical unit and `Mapped CSV` display would still share one row's history; the CSV importer emits one constant channel so this does not occur today.
- F-R1: see "Remaining" in section 2.
- `FixedPointValue -> double` min/max ordering (F-DG2 audit text) unchanged.

## 5. Commands and results

All from the worktree root, SDK from `global.json` (10.0.405):
- `dotnet restore OpenVehicleLab.slnx --locked-mode` - ok.
- `dotnet build OpenVehicleLab.slnx -c Release --no-restore` - 0 warnings, 0 errors.
- `dotnet test tests/OpenVehicleLab.Core.Tests -c Release` - 208 passed, 0 failed.
- `dotnet test tests/OpenVehicleLab.Storage.Tests -c Release` - 146 passed, 0 failed (4 explicit not run by default; the new harness is also explicit).
- `dotnet test tests/OpenVehicleLab.Desktop.Tests -c Release` - 81 passed.
- `dotnet test tests/OpenVehicleLab.Protocol.Tests -c Release` - 17 passed, 2 failed; `...Adapters.Wire.Tests` - 56 passed, 1 failed. All 3 failures are the known F-T1 case ("Compiled native C++ fixture producer not found"), identical to baseline, unrelated to this work.
- Reproductions: each test class above was run against unmodified production code first. Failing outputs recorded: F-C1 message assertion; F-DG2 3 of 4; F-DG3 27 of 49; F-R1 2 of 2 (numbers in section 3); F-R2 tight-quota test "Expected IOException but was null". F-FW2: the new helper did not exist before, so that test could not fail on baseline; instead `BareAggregateMessageHidesWrappedCausesAndIsUnbounded` asserts the baseline behaviour (`ex.Message` lacks the wrapped cause).
- No existing test was modified.

## 6. Coordination requests

1. `SignalChartProjection.GatherImportedSamples` (not mine) filters `SignalId` only. One-line change: replace the `Where` with `.Where(m => DiagnosticSensorCatalogBuilder.MatchesImportedRow(m, selectedRow))` (the helper is `internal`). Until then a split row's chart still plots both units' samples.
2. Optional: add `Channel` to `DiagnosticSensorCatalogRow` to remove display-key re-derivation (owner of the row type).
3. Optional (storage schema owner): `PRAGMA journal_size_limit` would reduce the ~4 MiB WAL plateau retained after checkpoint.
4. `docs/contracts/EVIDENCE.md` should gain the one-paragraph unit contract from section 2 (file not owned).

## 7. Privacy review

No host paths, real VINs/plates, captures or manuals added. Test strings use fake users (`demo`, `Jane Doe`) and a shape-only VIN. Tests write only to temp workspaces that are deleted. Nothing sent anywhere.

## 8. Study next

SQLite WAL file format and checkpointing; canonical serialization/hash stability; ReDoS vs hand-written scanners; monotonic vs wall clocks (`Stopwatch` vs `DateTime`); exception wrapping/`AggregateException.Flatten`.
