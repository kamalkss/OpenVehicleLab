# Agent 6 Workstream Report - RT1 Acquisition Readiness and Signal-Processing Research

- **Type:** research + specification + isolated reference fixtures. **No production code, tests, firmware or hardware were changed or touched.**
- **Branch / base:** `codex/batch-03a-rt1-readiness` @ base `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`. Ending commit: branch tip (see section 8).
- **Deliverables:** [09 spec](../09_RT1_TECHNICAL_SPECIFICATION.md), [10 foundations](../10_SIGNAL_PROCESSING_FOUNDATIONS.md), [11 embedded](../11_EMBEDDED_INTELLIGENCE_FEASIBILITY.md), [12 AI/MCP](../12_AI_MCP_READINESS.md), fixtures in `fixtures/synthetic/an1-reference/`.
- Deliberately not repeated here: the full findings table and every formula (they live in 09/10). This report explains the *ideas*, what was verified, and what the owner should do next.

---

## 1. Concepts, in the order they matter

### 1.1 "When was this value measured?" is three different questions
- **What it means:** an OBD reading has a request instant, a reply instant, a parse instant, a storage-admission instant, a commit instant, and an ECU measurement instant that nobody outside the ECU can observe.
- **Why it matters:** every later statistic (rates, alignment, correlation) inherits the timestamp's meaning. If values are stamped at request time but arrive 400 ms later, a "rate of change" is computed on shifted axes and cross-signal alignment is biased by a different amount per channel.
- **Previous behaviour:** one tick per record, read before the transport-lock wait (`ElmObservationSource.cs:138,153`). Probe `P6`: a 400 ms reply was persisted with a tick ~480 ms earlier than the reply completion.
- **What could go wrong:** AN1 silently treating the proxy as the sample instant; audit severity `Low` (F-R1) understating a High impact for analysis.
- **Proposed fix:** stamp stages 1-5 in the exchange engine, persist them additively (new envelope version, ADR), carry a `TickSemantics` tag so v1 data keeps a declared uncertainty (09 section 4). **Alternatives:** record nominal time at response completion (chosen), midpoint, or keep request start. **Trade-off:** the earliest/latest bound is honest; a single "exact" time does not exist.
- **Study next:** clock models in distributed systems (monotonic vs wall clock), measurement uncertainty.

### 1.2 Framing: a serial protocol is a FIFO, so correlation is by order, not by guess
- **Meaning:** the adapter answers each command exactly once, in order, terminated by `>`. The Nth frame belongs to the Nth command *even if it arrives after the timeout*.
- **Previous behaviour (reproduced):** bytes after the first `>` are discarded (N1); after a timeout the next command reads the previous reply (N2); a lone ISO-TP First Frame is accepted as complete (N3); error+data drops the data (N4).
- **Fix design:** persistent bounded buffer with carry; owed-frame state (`Draining`) so the next command is not written until the late frame arrives or a bounded drain expires, then the session faults rather than guess; strict ISO-TP assembly; echo check persisted. **Why this and not "send a flush command":** adapter behaviour on write-while-busy is unverified and extra transmissions conflict with the closed allow-list. **Failure modes:** drain too long (poll stall), too short (false `ResyncFailed`); both become measured parameters.
- **Testing method:** independent oracle with virtual time and byte-level fixtures (`framing_oracle.py`), so tests do not mirror production code.
- **Study next:** ISO 15765-2 (via legitimate access), the ELM327 command reference (not readable in this session), serial-protocol resynchronisation.

### 1.3 Per-ECU capability is evidence about a conversation, not about a car
- **Meaning:** `(responder, service, parameter)` has states Unknown / DeclaredSupported / DeclaredUnsupported / Observed / Conflict / Failed. Unknown-responder evidence never promotes a named ECU. `NoData` is not proof of "unsupported".
- **Previous behaviour:** the analysis-side `ObdCapabilityTracker` already keeps per-ECU state; the live session flattens discovery into a set of PIDs and persists discovery at tick 0 (N6).
- **Why this design:** it reuses existing types (`CapabilityAvailability`, `ObdCapabilityConflict`) and adds only two states (`Observed`, `Failed`) needed for decisions about polling; it makes no claim about vehicle applicability (kept in the separate verification ladder).

### 1.4 Soft real-time inside a monolith
- **Meaning:** with one serial adapter there is one server; "real-time" means bounded, *measured* lateness, not guaranteed deadlines. Utilisation `U = sum(L_i/p_i)`, earliest-deadline-first dispatch, drift-free `next_due += p`, skip (and count) instead of bursting, pause on backpressure instead of dropping.
- **Why not threads/timers per channel:** they would still serialise on the transport lock, drift after stalls, and be non-deterministic to test. A single loop with an injected `TimeProvider` is testable in virtual time.
- **Honest limit:** `U_max = 0.7` is a hypothesis; the measurement plan (09 section 11) exists to confirm or reject it.

### 1.5 Deterministic analysis (AN1)
- **Core ideas:** Welford/Chan instead of sum-of-squares; two-stack sliding windows instead of subtraction; sample-and-hold time weighting with a hold limit; explicit window validity; no imputation; CUSUM/Page-Hinkley only with declared baselines; correlation by hold-alignment with an age cap, per regime, association only. Derivations and failure modes: doc 10.
- **How it was verified:** every expected value is computed with exact rationals (`fractions.Fraction`) from definitions; streaming algorithms are separate float implementations used only to *measure* error. Hand checks are listed in the fixture README (mean 5 / M2 32; hold mean 18; CUSUM 0,0,1/2,2,9/2...; coverage 11/14).
- **A mistake caught by that discipline:** my first generated `note_mad` text claimed `median = 1.5`; the numeric value (0.5) was right. I found it while writing doc 10 by redoing the sort by hand, corrected the oracle and regenerated. Lesson: generated explanatory text is not evidence; the owner should review fixture notes, not only numbers.

### 1.6 Embedded and AI/MCP (appendices)
Short version: keep analysis on the host now; integer features on the device only after `G1` and a measured need; embedded inference is advisory research. For AI1: read-only, separate process, digest-verified snapshots, typed fields, no write tools, remote data transfer denied by default, `F-DG3` blocks exposure. Details and sources in 11 and 12. **No device numbers and no client-compatibility claims beyond the cited vendor pages were made.**

---

## 2. Finding reconciliation table (summary; detail in 09 section 3)

| Original claim | Reproduced? | Root cause | Fix (proposed, not implemented) | Test names (proposed) | Status |
|---|---|---|---|---|---|
| F-R1 tick pre-query vs post-reply | **Yes** (P6) | tick read before lock/await; one stamp for all | stage stamps + response-complete nominal time | `ExchangeTiming_*` (T02) | Open, spec'd |
| N1 bytes after `>` dropped | **Yes** (P1) | local buffer, `current[..promptIdx]` | persistent framer | `FrameReader_*` from `framing_expected.json` | New, spec'd |
| N2 stale reply after timeout | **Yes** (P3) | no owed-frame/drain state | FIFO + `Draining` + `ResyncFailed` | session fixtures | New, spec'd |
| N3 lone First Frame accepted | **Yes** (P2) | single-frame path falls through to raw bytes | strict assembly | isotp fixtures | New, spec'd |
| N4 error + data drops data; transcript not persisted | **Yes** (P5) | early return on error token | keep data + flag; persist clipped transcript | parser tests | New, needs owner policy |
| N5 anonymous key from `GetHashCode` | **Yes** (P4) | randomised hash, merge on identical text | ordinal keys | parser tests | New, Low |
| N6 discovery at tick 0, unioned PIDs | Read + P6 | placeholder timestamp; set union | per-responder, real timing | capability fixtures | New |
| N7-N13 | Read-only | see 09 | see 09 | - | New |
| R01-R09 (OVL-006B-R ledger) | **Not re-reproduced** | - | - | - | Resolved per ledgers; R01 receipt validation confirmed by reading |
| F-D2 (global freshness) | Read only | - | per-channel key (Batch 02) | existing tests | Resolved (accepted ledger) |

No `UNRESOLVED/BLOCKED` finding was *claimed fixed*; this workstream fixes none.

---

## 3. Commands run and results (exact)

All from the worktree root unless stated; no hardware, no network access by code.

| # | Command | Result |
|---|---|---|
| 1 | `git -C <repo> status` / `git log` | clean at `e5af2ae` before work |
| 2 | scratch probe: `dotnet run -c Release` in an out-of-repo scratch project compiling a copy of Core sources (SDK 10.0.405 present vs `global.json` 10.0.404 `latestPatch`) | built and ran; outputs `P1`-`P6` recorded in 09 section 3 and `framing_expected.json` -> `observed_baseline_behaviour` |
| 3 | `python -I fixtures/synthetic/an1-reference/an1_oracle.py` then `--check` | wrote 12,381 bytes; check: matches regeneration, exit 0 |
| 4 | `python -I .../framing_oracle.py` then `--check` | wrote 8,971 bytes; matches, exit 0 |
| 5 | `python -I .../capability_timing_oracle.py` then `--check` | wrote 5,375 bytes; matches, exit 0 |
| 6 | `grep` for local usernames/host paths in new docs and fixtures | no matches |
| - | `dotnet build`/`dotnet test` of the repository | **Not run**: no production or test code was changed; running them would add no evidence for this workstream and other agents are building concurrently. Honest gap: the repo was therefore not re-verified green by this workstream. |

Python version: 3.13.17 (`python --version`). Fixtures use only stdlib; determinism relies on exact `Fraction` arithmetic and IEEE-754 basic operations.

## 4. Resource measurements
None claimed. The only timing observations are the scripted-transport probe outputs (virtual delays chosen by me; host timer granularity visible, e.g. a 400 ms scripted delay completed ~480 ms after the stamp including polling granularity), which demonstrate *semantics*, not performance. Measurement plan: 09 section 11.

## 5. Unresolved items
1. Master-plan document with `R01`-`R09` could not be found; repo ledgers used (09 section 2.3).
2. Owner decisions needed: D-RT1-1 nominal sample time; R-F10 error+data policy; envelope v2 (T07); poll scheduler semantics (T11); committed-prefix reader (T12); finding schema (T17).
3. Adapter behaviour on write-while-busy and real ELM/STN timing: unverified (datasheet unreadable; physical gate `G3`).
4. Whether `Stopwatch` counts suspended time on Windows: not established; needed before the "suspend/resume starts a new segment" rule is finalised.
5. Bundled SQLite version vs the WAL-reset bug note (fixed in 3.51.3 / backports 3.44.6, 3.50.7): not checked in this workstream; flag for the storage owner.
6. Fixture gaps: hold clipping inside a mean; integer-feature fixture for doc 11; cross-platform float parity.
7. Primary papers (Welford, Chan et al., West, Page) were not accessed; secondary sources used and labelled.
8. ESP-IDF citations partly from the v6.1.1 stable page while the repo uses v5.4.5.

## 6. Coordination requests (files I do not own; no edits made)
- **Test owner (Core.Tests/TestSupport):** a `VirtualTimeElmTransport` + `TimeProvider` seam (T01) will need a location; please decide where test-only transports live.
- **Docs owner:** `docs/audit/11_PRIORITIZED_FINDINGS_AND_ROADMAP.md` could register N1-N13 and re-grade `F-R1` (Low -> High for RT1/AN1) if the lead accepts them; I did not edit audit files.
- **Storage owner:** check bundled SQLite version against the WAL-reset advisory; consider a committed-prefix reader contract (T12).
- **Lead:** supply the actual master plan if it exists outside the repo so `R01`-`R09` can be re-keyed.
- **Security-readiness agent (worktree `security-readiness`):** `F-DG3` redaction closure is a prerequisite for AI1 (doc 12).

## 7. Privacy review
Documents and fixtures contain no VIN, plate, location, capture, OEM data, host paths or usernames (grep above). ECU labels `7E8`/`7E9` are generic CAN response ids. The scratch probe lived outside the repository and is not committed. External content: URLs were fetched through a page-summarising tool; no repository content was sent to external services (queries contained only public topic terms and URLs). No secrets handled.

## 8. Commits
- `76f6eed` test(fixtures): independent RT1/AN1 reference oracles and expected values.
- `5907479` docs(batch-03a): specification 09-12, Agent 6 report, MAD note fix.
- A final small commit records this hash line only (report self-reference); the branch tip is the ending commit (`git rev-parse HEAD`).
