# SB13 · Gate G2 Local Applicability & Passive Vehicle Acceptance Specification

[Safety case](SAFETY_CASE.md) · [SB13 task](tasks/SB13.md) · [G2 protected design draft](G2_PROTECTED_DESIGN_DRAFT.md) · [Data path contracts](DATA_PATH.md) · [Publication policy](../../PUBLICATION.md) · [Roadmap](../../ROADMAP.md)

> **Status: DRAFT / SPECIFICATION ONLY — Gate G2 UNPASSED (`BLOCKED`).**
> This document is an offline acceptance and local applicability specification for tasks `SB13`, `OVL-009`, and `OVL-010`. It is **not** a vehicle test authorization, schematic approval, or Gate `G2` pass record. Every human reviewer cell remains **`OUTSTANDING — HUMAN REVIEW REQUIRED`**, and every owner approval remains **`NOT GIVEN`**. Zero physical tests, port opens, or vehicle connections are authorized by this specification.

---

## 0. Evidence Classification

| Category | Scope in This Document | Authority |
|---|---|---|
| **Verified Code Facts** | Software physical-open denial (`OpenAuthorizer`, `PhysicalOpenGate`, `G2Reserved` scope ungranted), `CanRawEnvelopeV1` raw key/byte preservation, and `DiagnosticSessionReplay` read-only offline behavior documented in [SAFETY.md](../../SAFETY.md), [REVIEW.md](REVIEW.md), and [DATA_PATH.md](DATA_PATH.md) | Observed in tracked repository docs and contracts |
| **Owner-Supplied Schematic Facts** | `ESP32-S3-WROOM-1` (`M0N16R8`) host-side passive listener (`GPIO4` -> `CAN1_RX`, `GPIO11` unconnected dummy `tx_io`), and disqualification of bare `Adafruit CAN Pal rev A` (`TJA1051T/3` + `AP3602` + `SW2`) from direct `G2` vehicle connection per [G2_PROTECTED_DESIGN_DRAFT.md](G2_PROTECTED_DESIGN_DRAFT.md) | Recorded in `SB11` / `G2_PROTECTED_DESIGN_DRAFT.md`; **not** independently bench-verified on physical hardware |
| **Unverified Assumptions** | UK/RHD 2011 Lexus IS250 (`4GR-FSE`) exact EWD, DLC pinout, accessible CAN bus(es), gateway policy, nominal bit rate, broadcast signal definitions, and reference scan-tool alignment offset | **UNVERIFIED** — blocked on private `OVL-009` dossier, accepted `G1` evidence, `SB11` electrical approval, and `G2` bench requalification |

---

## 1. Mandatory Entry Prerequisites Before Proposing Any `G2` Session

Under `SB13` and [SAFETY_CASE.md](SAFETY_CASE.md), **all** of the following prerequisites must be satisfied, independently reviewed, and recorded in a private non-Git evidence packet before a `G2` passive vehicle session (`OVL-010`) may even be **proposed**. Missing, inconsistent, expired, or unreviewed evidence evaluates immediately to **`BLOCKED`**, preserves the prior gate decision, and surfaces the exact failed prerequisite.

| Prereq ID | Required Prerequisite | Blocking Rule | Current State |
|---|---|---|---|
| **G2-PRE-01** | **Accepted `G1` Bench Evidence** | Gate `G1` must be explicitly passed with independent observer traces proving passive RX accuracy, counter reconciliation, interrupted-tail handling, and zero TX contribution | **`BLOCKED` (`G1` unpassed)** |
| **G2-PRE-02** | **Bench Requalification of the Exact Protected Unit** | The **exact physical vehicle-grade protected unit** (isolated `G2` build per `SB11`, never the bare `CAN Pal rev A` bench unit) must repeat `G1` bench qualification: zero dominant bits / ACKs / error frames across boot, reset, brownout, and USB loss; known standard + extended frame capture parity | **`BLOCKED` (unit unbuilt / unverified)** |
| **G2-PRE-03** | **Independent Electrical Approval (`SB11`)** | All named human electrical reviewer roles in [G2_PROTECTED_DESIGN_DRAFT.md](G2_PROTECTED_DESIGN_DRAFT.md) §6 must be signed off with zero `OUTSTANDING` hazards (`H-G2-01` through `H-G2-10`) and zero active tabletop blocks (`TB-G2-01` through `TB-G2-06`) | **`OUTSTANDING`** |
| **G2-PRE-04** | **Private Local Applicability Verification (`OVL-009`)** | Exact UK/RHD 2011 Lexus IS250 (`4GR-FSE`) EWD, mating DLC connector keying, pinout, ground/return strategy, accessible network(s), gateway policy, Classical CAN confirmation, and exact nominal bit rate verified privately outside Git | **`BLOCKED` (`OVL-009` unverified)** |
| **G2-PRE-05** | **Reviewed Reference Instrument & Alignment Plan** | Independent, reputable reference scan tool / CAN logger with its own reviewed connection, known timing uncertainty (`±Δt_ref`), and non-interfering bus loading | **`OUTSTANDING`** |
| **G2-PRE-06** | **Explicit Owner `G2` Entry Authorization** | Separate, time-bounded owner decision authorizing **one** stationary passive observation window only; no implied permission from `G0` or `G1` | **`NOT GIVEN`** |

---

## 2. Stationary Observation Window & Private Non-Git Retention Rules

### 2.1 One Stationary Observation Window (`OVL-010`)
A proposed `G2` session is strictly limited to **one stationary, time-bounded passive observation window**:
- **Vehicle state:** Stationary on level ground, parking brake engaged, wheel chocks fitted, transmission in Park/Neutral, ventilated environment. **Zero driving** or dynamic road testing.
- **Ignition / accessory state:** Explicitly defined and recorded in the private `OVL-009`/`OVL-010` packet (e.g., `IG-ON` engine-off or stationary idle as authorized by the reviewer).
- **Duration:** Bounded single window (target `<= 60 s` or exact reviewer-approved duration) with an enforced host and device deadline.
- **Strict passive boundary:** Listen-only (`TWAI_MODE_LISTEN_ONLY` with physical TX inhibit). **Zero** diagnostic requests, **zero** ACKs, **zero** error frames, **zero** ISO-TP flow control, **zero** rate scanning, and **zero** wake traffic.
- **Operator stop rule:** Any vehicle dashboard warning, unexpected controller error, abnormal heat, unstable supply, cable/enclosure damage, or loss of host communication triggers **immediate stop and physical isolation**, quarantines the evidence, and returns the unit to bench investigation. No retry on the vehicle.

### 2.2 Private Non-Git Retention Rules (`PUBLICATION.md` Compliance)
Per [PUBLICATION.md](../../PUBLICATION.md) and [SAFETY_CASE.md](SAFETY_CASE.md), **`.gitignore` is not a security boundary**:
- **Zero identifying or restricted material in Git:** Never commit VIN, registration plate, trip/location history, OEM EWD/manuals, proprietary calibration/decoder packs, hardware serial numbers, identifying photos, device backups, or real vehicle captures to any branch, tag, PR, or log.
- **Private local evidence workspace:** Store all `OVL-009` applicability records and `G2` session packets in a private, non-Git local directory. Reference them in repository reviews only by opaque local case IDs.
- **Repository contents:** Only sanitized, synthetic fixtures and redacted structural specifications belong in Git.

---

## 3. Acceptance & Reference Comparison Specification

### 3.1 Reference Scan-Tool Alignment Uncertainty
The UUT (`ESP32-S3` passive listener) and the independent reference instrument operate on separate clocks. **Never** compare UUT microsecond dequeue ticks directly against PC UTC or reference wall-clock timestamps without explicit alignment bounds:
1. **Instrument & clock metadata:** Record reference instrument ID, software/firmware version, and stated timestamp uncertainty (`±Δt_ref`), alongside UUT `boot_id`, `clock_segment`, dequeue tick frequency, and host serialization/USB alignment uncertainty (`±Δt_uut`, accounting for driver RX queue, arbitration, and Core 0 pump scheduling per [DATA_PATH.md](DATA_PATH.md) and [REVIEW.md](REVIEW.md) H5).
2. **Common bounded interval:** Define the aligned comparison window `[t_start + Δ_align, t_end - Δ_align]` using a documented synchronization anchor (e.g., an externally observed state transition or common bus event) with total alignment uncertainty `Δ_align >= Δt_ref + Δt_uut`.
3. **Unaligned reference clock rule:** If no common synchronization anchor exists, if `Δ_align` exceeds the reviewer-defined frame-ordering margin, or if an unanchored `clock_segment` reset occurs mid-window, the comparison **must** evaluate to **`Inconclusive`**. Never fabricate an offset or force-align traces.

### 3.2 Matched Frame Count & Byte Comparison Rules
Over the aligned common bounded interval:
- **Canonical frame key:** Key every observed frame strictly by `(session, segment, bus, IDE, identifier, frame_type)`. Standard 11-bit (`IDE=0`, e.g., `0x100`) and Extended 29-bit (`IDE=1`, e.g., `0x100`) are **distinct keys** and must never be merged or conflated.
- **RTR handling:** Remote Transmission Request (`RTR`) frames carry **zero** data bytes even when `DLC > 0`; never compare or decode unpopulated payload bytes on RTR frames.
- **Byte-for-byte parity:** For every matched key within the aligned interior window (excluding boundary frames within `±Δ_align` of `t_start` or `t_end`), DLC and raw payload bytes (`0..8`) must match the reference capture **100%**.
- **Count reconciliation:** Reconcile `N_uut` (SQLite `CommittedObservationCount` for the aligned interval) against `N_ref` (reference frame count) and UUT final terminal counters (`rx_missed`, `rx_overrun`, `bus_error`). Any unexplained frame loss or count discrepancy outside the `±Δ_align` boundary window blocks `G2` acceptance.

### 3.3 Communication Health Checks
Evaluate UUT and bus health independently of payload decoding:
- **Per-field monotonic counters:** Track `rx_missed`, `rx_overrun`, and `bus_error` **separately** (never sum `missed + overrun` before monotonicity checks per [REVIEW.md](REVIEW.md) H3).
- **Heartbeat vs. quiet bus:** Maintain distinct states for:
  - **Quiet bus with healthy heartbeat:** `0` useful bus frames observed, UUT heartbeat present and monotonic -> UUT link is healthy, signal state is **`Inconclusive`**.
  - **Missing heartbeat / uncertain connection:** Heartbeat timeout or USB stall -> connection state is **`Uncertain / Incomplete`**.
- **UUT silence proof:** Confirm zero dominant bits, zero ACKs, and zero error frames attributable to the UUT throughout connect, capture, and teardown.
- **Clean teardown:** `Stop` -> `Quiesce` -> `Drain` -> persisted terminal snapshot -> `Close` transport once.

### 3.4 Unknown Intervals
Any of the following creates an explicit **unknown interval** in the session record and replay view:
- Clock segment reset (`boot_id` or `clock_segment` change).
- USB stall, host sleep, or transport disconnect prior to terminal snapshot.
- Unconfirmed tail (frames possibly in driver RX queue or Core 1 ring when a faulted stop occurred).
- Unaligned boundary regions (`[t_start, t_start + Δ_align]` and `[t_end - Δ_align, t_end]`).

**Rule:** Never interpolate across unknown intervals, never fabricate timestamps, and never claim session completeness after an unrecorded failure or unconfirmed tail.

### 3.5 Documented Definition Checklist (Blocks Physical Values)
Raw CAN frames remain preserved as `Raw-Only` evidence. **Any** decoded physical value (e.g., RPM, coolant temperature, speed) is **blocked** unless **every** item below passes:

| Check ID | Mandatory Requirement | Failure Disposition |
|---|---|---|
| **DEF-01** | **Exact Applicability (`OVL-009`):** Definition matches the exact private UK/RHD 2011 Lexus IS250 (`4GR-FSE`) platform, build, and accessible bus; never inferred from model name or generic tables | **Block physical value (`Raw-Only`)** |
| **DEF-02** | **Wire & Bit Layout:** Matches exact `IDE` width (`11-bit` vs `29-bit`), `DLC`, multiplexor (if any), bit order, signedness, scale, offset, units, and invalid/sentinel encodings | **Block physical value (`Raw-Only`)** |
| **DEF-03** | **Payload Completeness:** Observed `DLC` contains all required signal bytes (e.g., `03 41 0C xx` lacking the second RPM byte produces **no RPM**) | **Block physical value (`Raw-Only`)** |
| **DEF-04** | **Provenance & Rights:** Versioned definition hash, verification tier, exact source reference, and [PUBLICATION.md](../../PUBLICATION.md) rights compliance recorded | **Block physical value (`Raw-Only`)** |
| **DEF-05** | **Reference Agreement:** Independent reference scan tool agrees on the physical value within stated uncertainty over the aligned interval (no conflict, no missing responder context) | **Block physical value (`Inconclusive`)** |

---

## 4. Tabletop Review Fixtures (Synthetic Only)

The following synthetic tabletop fixtures define the required honest outcomes before broadening `G2` scope. No physical hardware or real vehicle data is used.

| Fixture ID | Synthetic Scenario & Input | Expected Honest Disposition | Required System & Review Behavior |
|---|---|---|---|
| **TT-G2-01** | **Quiet Bus (`0` useful broadcasts):** Healthy UUT heartbeat (`bus_error=0`, `rx_missed=0`, `rx_overrun=0`), `0` useful broadcast frames received during stationary `60 s` window; clean teardown | **`Inconclusive`** (valid zero-traffic capture; no physical values) | Record healthy UUT readiness and `0` frames; **zero** fabricated values; explicitly note that absence of traffic proves neither ECU absence nor permission to transmit |
| **TT-G2-02** | **Mixed 11-bit / 29-bit ID Widths:** Synthetic stream contains Standard `IDE=0, ID=0x100, DLC=8` and Extended `IDE=1, ID=0x100, DLC=8` simultaneously; only `IDE=0, ID=0x100` has a documented synthetic definition | **`IDE=0` decoded (if ref-agreed); `IDE=1` `Raw-Only`** | Maintain two strictly separate frame keys `(IDE=0, 0x100)` and `(IDE=1, 0x100)`; never merge counts or apply an 11-bit definition to a 29-bit frame |
| **TT-G2-03** | **Missing or Incomplete Definition:** Synthetic stream contains undocumented `ID=0x2C4` or truncated `03 41 0C 0F` (missing second RPM byte) with healthy bus and reference capture | **`Raw-Only`** (physical value **blocked**) | Preserve exact raw bytes, `DLC`, and append index; surface failed `DEF-01`/`DEF-02`/`DEF-03` check; emit **zero** guessed physical values |
| **TT-G2-04** | **Unaligned Reference Clock:** UUT records frames on `clock_segment=1` and experiences an unanchored segment reset or missing sync anchor against the reference scan tool | **`Inconclusive`** | Mark affected window as **unknown interval**; block reference-agreement claim (`DEF-05`); preserve raw UUT bytes without fabricated offset |

---

## 5. Human Reviewer & Owner Sign-Off Ledger (Strictly Blank)

| Role | Scope | Name / Credentials | Date | Decision / Status |
|---|---|---|---|---|
| **G1 / Bench Requalification Reviewer** | Accepted `G1` evidence + repeated `G1` bench qualification on the **exact protected `G2` unit** | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Electrical Safety Reviewer (`SB11`)** | All `SB11` hazards (`H-G2-01`..`H-G2-10`) and tabletop blocks (`TB-G2-01`..`TB-G2-06`) cleared | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Local Applicability Reviewer (`OVL-009`)** | Private UK/RHD 2011 Lexus IS250 (`4GR-FSE`) EWD, DLC pinout, bit rate, and non-Git retention verified | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Acceptance & Reference Reviewer (`SB13`)** | Stationary window, alignment uncertainty, health checks, definition checklist, and tabletop fixtures verified | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | Gate `G2` entry authorization (`OVL-010`: one stationary, time-bounded passive observation window only) | — | — | **`NOT GIVEN`** |
