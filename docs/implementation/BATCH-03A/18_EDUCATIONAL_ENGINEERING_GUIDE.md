# 18 · Educational Engineering Guide

Purpose: explain *why* Batch 03A's changes are shaped the way they are. Each section: concept → old behaviour → what could go wrong → the fix → alternatives → how it was tested → what to study. Deeper per-workstream treatments are in reports 04–07 and 10–12; this guide connects them and does not repeat them.

## 1. Evidence has two kinds of correctness: structural and semantic (F-S4)
**Concept.** *Structural* validation asks "is this row well-formed?" (right storage class, enum in range, exactly the columns the kind requires). *Semantic* validation asks "is the claim true?" (does the value hash to the recorded digest; was it really measured). A cheap check can be run on every open; a semantic check needs re-computation.
**Before.** `InspectAsync` (shared by recovery preflight and terminal snapshots) checked cursor/segments/ordering but none of the kind-1/kind-2 payload columns. Replay *did* check them, so a file could be "inspected OK" and then fail — or worse, a non-STRICT file with a TEXT mantissa was silently coerced and the *coerced* value hashed.
**Fix.** Extend the one validator (never create a second validator that can disagree) with per-row SQL predicates and a once-per-distinct-value identifier check. Blob size uses `length(raw_bytes)`, which SQLite answers without loading the blob.
**Alternatives.** A per-row `GLOB` regex in SQL was ~4× slower than validating each *distinct* identifier once through the same Core constructors replay uses (one definition of the rules). Full replay on every inspect would be exact but O(bytes).
**Honest scope.** Inspection now proves *per-row structural* validity; it still does not recompute the OVL-CANON-1 digest, so a well-formed altered value is caught only by replay. Documented on the validator; never label shallow inspection as proof of payload integrity.
**Testing.** Raw SQL fixtures independent of the production writer; a differential test comparing "inspect" with "replay" over 46 corruption cases (49 of 53 tests failed before the fix). **Complexity:** O(n) rows in SQL plus O(d) distinct identifiers; allocation constant (+5 KB). **Failure modes:** predicate constants must follow enum changes (tests pin them). **Study:** SQLite storage classes and type affinity, STRICT tables, WAL snapshot isolation, covering indexes, differential testing.

## 2. Time is data: never invent it (F-DG1, R-001)
**Concept.** A timestamp is a claim about the physical world. Rate-of-change, windows, correlation and frequency analysis are only valid on *known elapsed time*. Six different things get called "time": source timestamp, source-relative time, import time, row order, inferred time, unknown. They are not interchangeable.
**Before.** A blank/unparseable timestamp in a timed CSV got `previous+1` tick inside the 1 kHz/1 MHz segment — an invented 1 ms (or 1 µs) that downstream math would treat as real.
**Fix.** Such rows go to a separate lazily-created `import-no-time` clock segment (ticks = data-row ordinal, `SourceSequence` keeps order). Existing consumers already refuse to compute over that segment, so **no contract change** was needed. Interleaved good/bad rows add at most one segment.
**The lesson in R-001.** While fixing timestamp parsing, a lenient `TimeOnly.TryParse` was added that accepts `2024-05-01T10:00:00` and *discards the date*. Two different days became the same instant; midnight crossings looked like clock resets. The author's tests and a differential on repository fixtures both missed it because no fixture contained that input shape. An independent reviewer found it by trying inputs the author had not. Fix: strict exact time-only formats. **Takeaways:** (1) lenient parsers are a source of silent wrong data; prefer exact formats and reject; (2) a differential test is only as good as the corpus; (3) the more fundamental the invariant (time), the more it deserves property-style tests (e.g. "adding one day adds exactly 86 400 000 ms").
**Study:** monotonic vs wall clocks, UTC/offset/DST ambiguity, irregular sampling, `DateTimeStyles`, culture-invariant parsing, missing-data semantics.

## 3. Reproducible builds: the test passed because of leftovers (F-T1)
**Concept.** A verification result is only evidence if it can be reproduced from source. Gitignored build outputs are hidden inputs.
**Before.** Batch 02's "440 pass" depended on an untracked `firmware/protocol/build/…exe`. In a clean worktree three native-interop tests fail (reproduced: 437/440). The compiler (`cl`, CMake, Ninja) exists only inside Visual Studio Build Tools and is not on a normal shell PATH.
**Fix.** `tools/build-native-fixtures.ps1` discovers the toolchain (PATH, else `vswhere`/`vcvars64`), builds with the existing CMakeLists, runs ctest, asserts the executable; distinct exit codes (2 prerequisite, 3 compile, 4 native tests, 5 missing exe). `tools/verify-all.ps1` orchestrates restore (`--locked-mode`), build, native, five test projects, six oracles, Desktop smoke; failed prerequisites make dependents **NOT RUN = failure**; nothing skips silently. A missing native fixture is a **hard failure**: interop evidence must never "pass by omission".
**Alternatives.** Skip-if-missing (rejected: silent green), commit binaries (rejected: untrusted artifacts), new build system (rejected: overkill).
**Known gap (R-008).** A test project that discovers zero tests still reports PASS — assert a minimum count.
**Study:** hermetic builds, lock files, process trees/timeouts on Windows, `vswhere`, exit-code design.

## 4. Resource bounds, bounded work and honest accounting (F-SEC1, F-R2, F-FW2, R-002/R-003)
- **Unbounded reads (F-SEC1).** `ReadLine()` on a 24 MiB single-line file allocated 184 MB before any limit applied. Fix: count delimiters in place within a cap equal to the reader's own maximum header; allocation fell to ~24 KB. *Principle:* cap before you allocate, and make the cap equal the downstream limit so you can't accept what the next stage will reject.
- **Quota accounting (F-R2).** A logical byte estimate ignored clock-segment strings, `-shm` and B-tree/WAL overhead. Rather than add an arbitrary safety margin, the overshoot was *measured* and shown to be a constant (≈4.2 MiB WAL plateau + 32 KiB + one batch) independent of session length, and documented. *Principle:* a limit you can't state precisely is a hope.
- **Error context (F-FW2).** .NET 10 already lists inner messages of an `AggregateException`; what was hidden were wrapped causes. A bounded flatten (8 causes, depth 4, 2000 chars) keeps diagnostics useful without unbounded output.
- **Transient OS failures (R-002).** On Windows a scanner or indexer can briefly hold a file without delete-sharing, so an atomic rename fails ~0.3 % of the time. Retry *inside* the held lock, bounded (≤10, ≈450 ms), cancellation-aware, never for "not found". **R-003 (open):** the polling lock is unfair, so a releasing process can immediately re-take it and starve waiters — a queueing/fairness problem, not a bug in mutual exclusion.
**Study:** Windows sharing modes, `MoveFileEx`, mutual exclusion vs fairness vs liveness, backoff with jitter, `GC.GetAllocatedBytesForCurrentThread` for deterministic allocation tests.

## 5. Identity: a key must contain everything that distinguishes the thing (F-DG2, R-004)
Merging observations by `SignalId` alone lets °C and °F share min/max. The key is `(SignalId, Channel, Unit)`. The interaction bug (chart still merged) shows that fixing a key in *one* consumer isn't fixing the key: grep for every use. Two other consumers remain unaudited.

## 6. Privacy by construction (F-DG3, P-1)
Redaction by blacklist leaks whatever the blacklist forgot (`C:/…`, `(VIN)`). The fix broadened token handling and added a seeded fuzz with an independent oracle; residuals are documented. Git **history** is part of what you publish: earlier revisions held local paths and every commit carries a personal e-mail — a *decision* about sanitization belongs to the owner before any visibility change.

## 7. Real-time acquisition (RT1 — reports 09, 12 detail)
Key facts the research established: the stored tick is a request-start proxy (a 400 ms reply was stamped ~480 ms early); bytes after the first `>` are dropped; after a timeout the late reply is consumed by the next command so request and payload pair wrongly; discovery evidence is stamped at tick 0. Nine timing stages (request start → write complete → first byte → response complete → host observation → storage admission → confirmed persistence → ECU time) must be separate fields because latency is only knowable between stages you actually timestamped. Scheduling proposal: earliest-deadline-first with drift-free "next due" and skip-and-count on overload — overload must be *visible*, never silent.

## 8. Signal processing (AN1 — report 10 details)
Prefer numerically stable single-pass algorithms (Welford/pairwise) over `E[x²]−E[x]²` (catastrophic cancellation); use median/MAD where outliers matter; window by *time* not sample count when sampling is irregular; define validity (minimum coverage, no gaps) before computing; correlate only after explicit alignment. Reference values were produced by independent Python oracles with hand-checkable rationals — the point is that production code is tested against numbers it did not generate.

## 9. Embedded and AI (reports 11, 12)
No ESP32 inference measurement exists; the recommended default is host-side analysis with deterministic features optionally on-device. For AI/MCP the governing rules are: immutable approved snapshots, bounded results, no command capability, treat all imported text as hostile input (prompt injection), and no remote model transfer without explicit consent.

## 10. Method lessons from this batch
1. **Reproduce first, then fix** — 49/53, 11/32, 4/10 tests failed before their fixes.
2. **Several audit findings were partly wrong** (F-C1, F-FW2, F-P1 text). Read the source; don't trust a label.
3. **Independent review pays**: it found 1 High regression and 2 Medium issues that all green tests missed. It is the same model family, not an external human review.
4. **Benchmarks lie quietly**: run-order drift exceeded inter-tree differences; interleave and report ratios with caveats.

## What to study next
SQLite internals (pager, WAL, STRICT), "Designing Data-Intensive Applications" chs. on consistency/time, Windows file semantics, Welford/West online variance, CUSUM/Page-Hinkley, ISO-TP (ISO 15765-2) framing from public descriptions, the MCP specification's security guidance.
