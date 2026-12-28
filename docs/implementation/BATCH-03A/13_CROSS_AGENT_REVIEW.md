# 13 - Cross-agent adversarial review of Batch 03A (integration `8c005a6`)

**Reviewer:** Agent 7. **Nature:** independent-agent adversarial review (same model family), **not an external human review**. It does not constitute owner acceptance, merge approval or hardware validation.
**Reviewed:** `codex/batch-03a-integration` @ `8c005a6` against base `e5af2ae` (`git diff e5af2ae..codex/batch-03a-integration -- src tests tools`, 26 files, +2579/-96, no csproj/props/lock/global.json change), plus reports 04-12. Method: read all production diffs and tests, reproduce in throwaway worktrees (`scratch-review` @ integration, `scratch-review-base` @ `e5af2ae`, plus scratch console projects), no edits to src/tests/tools/firmware, no build/test in `integration/`. Findings: `findings/R-001.md` ... `R-009.md`.

## Summary table

| ID | Sev | Component | One line | Status |
|---|---|---|---|---|
| R-001 | **High** | Core CSV import (F-DG1 side change) | ISO `T` timestamps without offset lose their date via `TimeOnly.TryParse`; regression vs baseline, reproduced through SQLite | Open - **blocks integration** |
| R-002 | Medium | Core `AtomicLockedJsonFile` | `File.Move` rename-over fails transiently (8-11 / 3000 even single-process); no retry; explains Agent 3's `UnauthorizedAccessException` | Open (pre-existing) |
| R-003 | Medium | Core `AtomicLockedJsonFile` | Barging poll lock starves waiters -> `LockTimeout` at >= 8 contenders; explains Agent 3's 5 s timeout | Open (pre-existing) |
| R-004 | Medium | Core `SignalChartProjection` | F-DG2 splits catalog rows but chart still merges units | Open (acknowledged by Agent 4) |
| R-005 | Low | Storage F-S4 | whole-Inspect ~1.9x (rounds 1.4-2.2x) at 4 KiB payload; "<2x" unproven | Open |
| R-006 | Low | tests (F-DG1c) | offset-timestamp test uses a January date on a GMT host, cannot fail on baseline; report 05 mis-states host | Open |
| R-007 | Low | Core redaction F-DG3 | `//host/share`, `%VAR%/` not redacted; report text about "Jane survives" inaccurate | Open |
| R-008 | Low | tools/verify-all.ps1 | vacuous test project (0 tests / no summary) = PASS; AN1 oracles not wired | Open |
| R-009 | Low | docs / F-S4 | doc 09 shows F-R1/F-R2 "Open" on a tree that fixes them; recovery-preflight behaviour change unpinned | Open |

## Verdict per workstream

| Workstream | Verdict | Basis |
|---|---|---|
| 04 SQLite F-S4 | **Accept with conditions** | Predicates match `ReadRecordsAsync` constructor rules (checked column by column; enum domains, exponent range, truth table, storage classes, 3-valued-logic guard). Tests use the deep reader as independent oracle and raw-SQL fixtures (not mirroring). No legacy-valid rejection found. Conditions: R-005 qualification, R-009 recovery test. |
| 05 Import F-DG1 | **REJECT until R-001 fixed** | Core idea (no-time segment, lazy single segment, interleaving valid through SQLite - verified) is sound, but the bundled timestamp-parser change introduced a High silent-wrong-time regression and an unguarded test (R-006). Differential "byte-identical" claim was true only for the inputs tried. |
| 06 Reproducibility F-T1 | **Accept with conditions** | No injection/kill-scope problems; guards on BuildDir sound. R-008. Does not solve flaky Core tests (R-002/R-003). |
| 07 Resource F-C1/F-DG2/F-DG3/F-R1/F-R2/F-FW2 | **Accept with conditions** | F-C1 honest (no production `%` path: verified, only CSV mapper/OBD display units; canonical bytes untouched). F-R1 correct (tick taken after await, `Elapsed.Ticks/10` verified; discovery events keep tick 0; monotonic). F-R2: quota only enforced at append, finalisation not blocked; accounting change affects a single batch only (file sizes already cumulative) - no regression found. Conditions: R-004, R-007. |
| 08 Security/publication F-SEC1/F-P1 | **Accept** | F-SEC1 scan cap equals reader's max header; behaviour preserved. F-P1 status text matches git history; no accepted/validated overstatement found. Privacy/licence content is analysis, not verified legal advice. |
| 09-12 RT1/AN1 research | **Accept as research** | N1 (`ReadUntilPromptAsync` discards text after `>`), N3 (lone First Frame accepted `Ok` with PCI bytes) confirmed by code reading; N2 (no drain after timeout) confirmed by reading (no flush path; not re-run); F-R1 baseline claim confirmed. Oracles regenerate byte-identically. Hedging on hardware/ML is appropriate. R-009(1) stale status table. |

**Integration gate:** unresolved High regression R-001 => **do not integrate/merge until fixed and re-verified**. R-002/R-003 are not Batch 03A regressions but make `verify-all` non-deterministic; recommend fix or documented tolerance before relying on it as a gate.

## Intermittent `LocalJsonStorageConcurrencyTests` (Agent 3)
Two separate causes, both reproduced outside the test suite with a scratch harness against `AtomicLockedJsonFile`:
1. `UnauthorizedAccessException` from `File.Move` is **not** a race in the lock protocol (all in-protocol access is serialized); it is a Windows rename-over transient with external handles, reproduced even single-process (R-002).
2. 5 s `LockTimeout` is **lock starvation** (barging poll loop + fsync in the critical section), reproduced with 8 and 16 processes (R-003).
Fixes recommended in the finding files; none applied.

## Spot checks that did NOT yield findings
SQLite predicate NULL-safety and enum/exponent constants; `ValidateDistinctIdentifiers` error handling; F-C1 unit contract vs canonical bytes; F-DG1 interleaved-segment persistence and replay open (probe); quota not applied on finalisation; no csproj/props/lock changes; F-SEC1 cap; tools path-scope and kill scope; ELM tick monotonicity.

## What I could not check
Full test suite result of the integration tree (a verification run was executing; I ran only my own probes); Desktop/WPF behaviour; Linux/macOS paths of the PS scripts; native C++ build; whether Defender, specifically, is the external actor in R-002 (inferred from single-process reproduction); recovery of corrupt-prefix sessions (R-009.2, code reading only); redaction against real user input; vendor-page/licence facts and the history/e-mail privacy scan in report 08 (not re-run); cross-platform float parity of AN1 oracles; benchmark numbers are from a loaded machine and indicative only; I did not review firmware or the CAN/wire workstreams (outside Batch 03A scope).
I accidentally ran the AN1 oracles with a non-existent `--verify` flag in `integration/`; they rewrote their JSON byte-identically (`git status` clean).
