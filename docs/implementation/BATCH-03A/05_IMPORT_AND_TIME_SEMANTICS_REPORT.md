# Batch 03A - Agent 2: Import and temporal correctness (F-DG1)

Baseline `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`; branch `codex/batch-03a-import-time-semantics`. Ending commit: see `git log` (recorded in the hand-off message). Software only; synthetic data only.

## 1. Concepts: six different things that all look like "a time"

| Kind | Example | May be shown as measurement time? |
|---|---|---|
| Actual source timestamp | `2024-01-01 00:00:01.500` in the file | Yes, labelled with its timezone knowledge |
| Source-provided relative time | `Seconds` column `1.5` | Yes (relative to an unknown origin) |
| Import execution time | "today" when the file is opened | Never |
| Source row order | 3rd data row | Order only, no elapsed time |
| Explicitly inferred timing | user-declared fixed rate | Only if declared and labelled (not offered today) |
| Unknown measurement time | blank / `BAD_TS` cell | Must be stated as unknown |

A `ClockSegment` is a promise: "ticks inside this segment are on one continuous clock, so subtracting them is an elapsed time". Anything downstream (rate of change, charts, windows, overlays) trusts that promise. Putting a made-up tick into a 1 MHz segment breaks the promise silently.

## 2. Previous behaviour and what could go wrong

`CsvImportObservationSource` (old lines 192-197): a row of a timed CSV whose timestamp cell was blank, unparseable, or whose column was missing got `prevTicks + 1` **inside the active timed segment** (1 tick = 1 microsecond at 1 MHz, 1 ms for wall clock). Audit repro `0.000, 1.000, BAD_TS, 2.000` gave row 3 the time 1.000001 s. Worse than the audit stated, three more routes reached the same branch: `TimestampColumnIndex == null` with a timed kind (every row stamped 1,2,3 us in a "relative seconds" clock), row shorter than the timestamp column, and overflowing values (`1e300`: the `(long)` cast saturated, so the row got a bogus huge tick that then forced a "backwards" segment split).
Consequences: wrong deltas, wrong `AverageRateOfChangePerSecond`, the invented point drawn on a time axis, and the 1 us gap hiding that the true gap is unknown.

## 3. Fix (smallest compatible)

1. Rows without a usable time go to **one lazily created `import-no-time` ClockSegment** (1 Hz label, ticks = data-row ordinal), announced on first use. This segment kind is *already* the repository's contract for "no reliable time": `SignalChartProjection`, `SignalSummaryStatistics`, `OfflineDiagnosticInvestigator` ("lacks reliable timestamps") and the catalog formatter ("row #N (no clock)") all already special-case it. No contract change.
2. Timed rows keep their real ticks and the timed segment; the untimed row is simply absent from the timed series (true elapsed time between the surrounding valid rows is still correct). At most one extra segment is created, so alternating bad/good rows cannot exhaust `DefaultMaxClockSegments` (compared with "new timed segment per bad row", which would).
3. No timestamp column (`TimestampColumnIndex == null`) now behaves as `MissingTime` from the start (no empty timed segment claimed).
4. `CsvSignalMapper.TryParseTimestamp`: (a) relative seconds that do not fit a `long` tick count are rejected (row becomes untimed) instead of saturating; (b) time-of-day-only wall-clock text (`10:30:00`) previously got *today's date* (output differed day to day) and now maps to a fixed reference day (ms of day); (c) offset-bearing text (`...Z`, `+02:00`) is converted to UTC deterministically instead of to the machine's local zone (via `DateTimeOffset` with `AssumeUniversal`); no-offset text is unchanged.

Alternatives considered: (A) new timed segment per bad row - rejected, segment-limit exhaustion and noisy; (B) reject the row/abort import - rejected, loses measurement values the user imported deliberately and changes existing success behaviour; (C) synthetic "row ordinal" ticks in the timed segment - this is the defect. (D) a new `QualityEvent` kind or contract field for "unknown time" would be more expressive but needs a contract change (not permitted); see proposal below.

Complexity: O(1) extra state per row; no extra allocations per row. Failure mode: a file where every row is untimed yields an empty announced timed segment 1 plus no-time segment 2 (cosmetic; MissingTime avoids it).

## 4. Behaviour matrix verified (tests in `CsvTimeSemanticsTests`)

| Case | Behaviour now |
|---|---|
| Blank/BAD/short-row/overflow timestamp in timed CSV | row in `import-no-time` seg, ordinal tick, `SourceSequence` preserves order |
| No timestamp column + timed kind | whole file `import-no-time` |
| MissingTime kind | unchanged (ticks = ordinal, no-time) |
| Duplicate timestamps | same segment, row order preserved, no sorting |
| Out-of-order timestamps | new timed segment (unchanged, never sorted) |
| Negative relative time | preserved as source-provided (ticks negative); documented, unchanged |
| Large representable values | exact ticks (9e12 s -> 9e18 ticks) |
| Irregular sampling | exact source ticks |
| Valid zero vs blank/`-` vs `abc` | Valid(0) / Missing / Missing / Invalid, each with its own time |
| de-DE, tr-TR, ar-SA, fa-IR current culture; decimal comma | identical output (parsing uses `InvariantCulture` explicitly) |
| DST gap/overlap wall-clock | no zone rules applied; equal readings equal; segment kind keeps "unspecified-tz" |
| CarScanner long format | same untimed handling |

Consumers confirmed (code + tests): rate of change requires a reliable-time segment and >=2 valid timed points (`SignalSummaryStatistics.Compute`, test `RateOfChange...`/`UntimedSegment...`); charts return `MissingTime` for no-time segments; `DualSignalChartProjection` overlays only samples in one shared segment, so timed vs untimed rows are never aligned (test `CorrelationDoesNotAlign...`); the catalog formatter shows "row #N (no clock)".

## 5. Measurements

Hand-built differential: baseline Core built from `git archive e5af2ae` vs new Core, same dump program over both repo fixtures (`fixtures/synthetic/diagnostics-v1/*.csv`) plus 4 synthetic variants (relative with backwards jump, wall-clock with backwards jump, no timestamps, header-only-like): 77 lines of segment+sample output, **byte-identical** (65 samples). A bad-timestamp file differs exactly as intended. Throughput: 99,000-row file with 50% bad timestamps, 3 interleaved runs each (process incl. startup, noisy, other agents running): base 1.89/1.93/2.83 s, new 1.95/1.97/2.80 s, i.e. no measurable difference. Memory unchanged by construction (O(1) state).

## 6. Commands and results

- Failing-first (unmodified code): `dotnet test tests/OpenVehicleLab.Core.Tests -c Release --filter FullyQualifiedName~CsvTimeSemanticsTests` -> Failed 11, Passed 21, Total 32 (e.g. `Expected "import-no-time" But was "import-relative-seconds"`; stats `Max` expected 200 but was 5000; time-of-day `Expected 37800000 But was 1797503400000` = anchored to the run date).
- After fix, same command: Passed 32, Failed 0.
- Full `dotnet test tests/OpenVehicleLab.Core.Tests -c Release`: Passed 176, Failed 0, Skipped 2 (pre-existing skips).
- Full `dotnet test tests/OpenVehicleLab.Storage.Tests -c Release`: Passed 137, Failed 0 (includes import -> SQLite -> replay -> window tests on the fixtures).
- No existing test was edited.

## 7. Finding reconciliation

| Claim | Reproduced | Root cause | Fix | Tests | Status |
|---|---|---|---|---|---|
| F-DG1 invented +1 tick in timed segment | Yes (plus 3 extra routes) | `else` branch reused `prevTicks+1` in timed segment | no-time segment for unknown-time rows | `UnparseableTimestamp...`, `BlankTimestamp...`, `MissingTimestampColumn...`, `TimestampColumnBeyondShortRow...`, `AllTimestampsInvalid...`, `WallClockUnparseable...`, `CarScannerLong...` | Fixed |
| (new) relative-seconds overflow saturates | Yes | unchecked cast | reject | `OverflowingRelativeSeconds...` | Fixed |
| (new) time-only wall clock anchored to run date | Yes | `DateTime.TryParse` | fixed reference day | `TimeOfDayOnly...` | Fixed |
| (new) offset text converted to machine zone | Not reproducible here (host is UTC-like); by .NET semantics | `DateTime.TryParse` | `DateTimeOffset` + AssumeUniversal | `OffsetBearing...` (guards, cannot fail on a UTC host) | Fixed, verification limited |

## 8. Unresolved / coordination

- **Contract proposal (not implemented)**: `import-no-time` conflates "no clock" with "row order". A future minimal field (e.g. `ClockSegment` kind `import-row-order`, or a `QualityKind.UnknownTime` event per untimed row) would let exporters/GUI count how many rows lost their time. Needs lead decision (shared contracts).
- Ambiguous `MM/dd/yyyy` vs `dd/MM/yyyy`: the first matching format wins (US order). `03/04/2024 10:00:00.000` is silently month-first. Needs an explicit date-order import option (CsvImportOptions + Desktop UI) or rejection; behaviour pinned/undocumented by tests, not changed to avoid altering historical imports. Request to lead / Desktop owner.
- Wall-clock kind stores wall-clock reading as ms since 1970 treating it as UTC; labelled "unspecified-tz", DST ambiguity not resolvable. GUI should keep showing the tz note.
- Relative-seconds text such as `1:30` is parsed as TimeSpan 1h30m (fallback after double parse); pre-existing, unchanged.
- GUI/Desktop (not mine): `ImportCsvWindow` should show how many rows were imported without time (`ClockSegmentCount` > 1 with an `import-no-time` segment). `CsvPreviewResult` (Agent 5) calls `TryParseTimestamp`; its suggestion logic is unaffected (relative parse of time-only text still wins first).
- Import -> replay -> export: segments/ticks/`SourceSequence` persist unchanged (Storage tests green); the exporter writes `segment_id,ticks` plus manifest clock kinds, so `import-no-time` is visible to reimporters; the export CSV is not a supported import format (no timestamp semantics round-trip). A Storage-level regression test for untimed rows through SQLite was not added (outside owned paths): suggest one in `DurableDiagnosticReplayTests`.
- Replay presentation-time limits: replay reads recorded ticks; no wall-time pacing exists in Core, so nothing to disclose beyond segment kinds. History/comparison stores operate on session metadata, not CSV row timing (not changed).

## 9. Study next

`ClockSegment` + `SignalSummaryStatistics.ComputeFromSeries` (how a time contract is consumed), `DateTimeOffset` vs `DateTime` kinds in .NET, IEEE-754 double to integer casts, and the Batch 02 evidence/canonical contracts.

## 10. Privacy review

Synthetic values only; no host paths or real data in committed files (scratch comparison lived outside the repo).
