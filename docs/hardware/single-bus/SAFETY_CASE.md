# One-transceiver electrical review and release gates

[Overview](README.md) · [Gate authority](../../SAFETY.md) · [Original unsigned G1 checkpoint](../../tasks/OVL-007-G1-BENCH-CHECKPOINT.md)

This is a requirements and evidence sheet. It is neither a wiring diagram nor a construction or test authorization. A qualified automotive electronics reviewer must approve the exact schematic, harness, fault envelope and measurement setup before physical work. No automotive suitability is established.

## Existing equipment

Evaluate the owner’s ESP32-S3 and CAN Pal first. The [reference design comparison](HANDOFF.md) identifies what transfers to this project. The proposed isolated vehicle revision is an engineering recommendation subject to review. The article’s shared ground and power arrangement carry no approval here. The passive bench listener and any future diagnostic reader must remain distinct configurations.

## Choose the physical boundary

| Revision | One unit under test | Other equipment | Decision |
|---|---|---|---|
| Bench A | Owner-reported ESP32-S3 N16R8 and Adafruit CAN Pal TJA1051T/3. Hardware TXD recessive and silent mode independent of firmware | Existing draft specifies a separate ESP32 generator with its own transceiver and independent instrumentation | Keep local to the isolated desk network. Verify board revision, actual flash and power limits first |
| Bench A with only one loose transceiver | Same listener | Independently sourced, reviewed CAN traffic instrument with its own physical interface capable of a controlled unacknowledged stream, plus independent observation of listener silence | Alternative requiring a revised G1 checkpoint. A lone silent listener cannot create or validate traffic. If no source exists, remain at G0 |
| Vehicle P | S3 on PC side. One high-speed Classical CAN receiver/transceiver on protected, isolated bus side. One-way isolated RX. Hardware-driven silent and recessive states independent of software | No generator, no vehicle terminator, no shared debug path. Reference equipment needs its own reviewed connection | Preferred passive vehicle architecture subject to SB11 and repeated bench qualification of this actual build |
| Vehicle D | Separate active design with one transceiver per unit, reviewed fail-silent enable circuitry and independent cutoff | Independent reference instrument, isolated ECU simulator first | Optional G3 engineering programme. Never unlock P or repurpose the generator |

**Power concept.** Keep vehicle battery power outside the first design. Specify host USB power with input current protection and a rated isolated DC/DC supply for the bus domain. Document startup current, brownout response, fault energy, thermal limits and the reference path for the bus-side supply. Budget the isolator's propagation delay and logic thresholds, including either side unpowered. A second USB cable, grounded scope, shield connection or programmer can bridge isolation. Include every accessory in the reviewed circuit. Disconnect from the vehicle for all maintenance, programming and debug. An integrated isolated transceiver may reduce parts only if its exact variant satisfies receive-only behaviour, power isolation and fault requirements. Isolation alone cannot guarantee silence.

**Connector and protection.** Obtain the exact UK/RHD 2011 IS250 4GR-FSE electrical wiring diagram and build applicability privately. Verify the mating connector, orientation from both ends, pin continuity, ground strategy, accessible network, gateway policy, protocol and nominal bit rate. Do not infer these from model name, generic DLC tables or a female pigtail. Specify a keyed, strain-relieved, insulated harness with only reviewed conductors populated, short stub and no vehicle supply path. Require transceiver and connector-side protection coordinated for common-mode range, ESD, shorts, reverse exposure and transient energy. Review bus capacitance, input impedance powered and unpowered, leakage, return paths, shield, PCB spacing, enclosure, vibration and temperature. Prefer a vehicle PCB without any termination footprint over a user switch. No breadboard or loose development wiring on the vehicle.

[Adafruit's pinout](https://learn.adafruit.com/adafruit-can-pal/pinouts) documents selectable 120 Ω termination and SLNT. The [NXP TJA1051 family datasheet](https://www.nxp.com/docs/en/data-sheet/TJA1051.pdf) distinguishes VIO variants, supply requirements and fault behaviour. Device features do not validate the breakout, protection or harness. [TI's ISO1042 overview](https://www.ti.com/product/ISO1042) illustrates the isolated interface category only. No part selection or procurement is approved. Sources consulted 2026-12-17.

## Failures that veto progression

| Hazard and consequence | Required mitigation | Independent evidence and stop rule |
|---|---|---|
| Firmware or boot transient dominates the bus | No physical drive path from MCU in P, passive bias valid through reset and loss of either rail | Independent observation across idle, boot, reset, application failure and rail transitions. Any attributable dominant bit, ACK or error frame fails |
| Bus loaded while unpowered or mis-terminated | No additional termination in P. G1 termination belongs only to its dedicated test network | Schematic, inspection, fixture measurements against reviewer-defined limits. Missing limits or unexpected loading blocks |
| Wrong connector, supply injection, PC ground loop | Keying, isolated domains, excluded battery contact, reviewed return network | Pin-by-pin harness evidence and isolation review with all accessories. Any unexplained path blocks |
| Wrong protocol, FD traffic or hidden gateway | Exact documentation and independent reference. ESP32-S3 plan limited to Classical CAN | Unknown rate or bus type blocks connection. No rate scan or wake traffic. Silence never authorizes requesting data |
| Lost USB, stalled sink, Windows sleep or device reboot | Device deadline, fail idle, no auto-rearm, preserve committed prefix | Fault injection before and after start, during stop and on reconnect. No silent Complete or new capture |
| False sensor reading or stale data | Preserve raw frames, label provenance and age, require independent mapping | Wrong vehicle/variant, missing segment or conflicting reference suppresses value. No diagnostic conclusion |
| Vehicle warning, unexpected controller error, heat, unstable supply, cable damage | Document operator stop and safe isolation procedure before review | Stop immediately under the reviewed procedure, quarantine evidence and return to bench. No retry or driving |

## Split the circular checkpoint before any work

The present draft requires all items confirmed before power, although identification, backup and observations require powered hardware. Keep it unsigned. Propose separate decisions with scope, expiry, named reviewer and recorded evidence. A blank, stale or conflicting entry always blocks.

1. **G0 dossier.** Exact board and transceiver revisions, schematic, unpowered review, SDK and artifact manifests, fixture and observer plan, stop criteria, no-TX guard and software results. Resolve the earlier OVL-006H-B scope explicitly with the owner. No implied permission from a previous synthetic task.
2. **G1 identification only, separately authorized.** Restricted to the specified disconnected bench devices and named non-destructive operations after review. Record actual target, memory, recovery feasibility and protected backup evidence. Any mismatch invalidates the manifest. No write authority.
3. **G1 image and bench session decisions.** Separate owner approval for each image/target pair and then for the isolated exercise. Record build commit, IDF revision, sdkconfig, partition layout, binary hashes, device role and independent test setup. A script accepting a token cannot grant permission.
4. **G1 exit review.** Independent trace must distinguish the listener from other participants. Demonstrate no ACK, error or data contribution, including reset and power transitions. Capture known standard and extended patterns, match bytes/order and counts over a common bounded interval, reconcile all counters, preserve digest on reopen and demonstrate an interrupted session with unknown tail. Zero unexplained losses. A logic-level trace alone cannot establish bus loading or isolation. No self-certification by software.
5. **G2 entry.** Independently approve the exact vehicle revision, repeat relevant bench evidence on that revision, verify vehicle-specific documentation, protected harness and private evidence location. Owner separately approves a stationary, time-bounded passive observation. No diagnostic requests, ACK, error frames or flow control. No driving. G2 exit requires reference agreement for what was visible, clean teardown and review of all anomalies. Zero traffic is inconclusive about signals.
6. **G3 entry.** New safety case, exact vehicle protocol and ECU support, commercial reference, reviewed traffic and timeout budget, independent active-device bench results, explicit owner decision. G2 silence evidence cannot qualify an active design. G4 and G5 remain separate.

## SB11 · Protected one-channel vehicle design (G2 draft evaluation)

> **Status: DRAFT (`SB11`) — Gate `G2` UNPASSED.** Detailed quantitative fault/hazard tables, architecture comparisons, and blank human reviewer sign-off cells are maintained in [G2_PROTECTED_DESIGN_DRAFT.md](G2_PROTECTED_DESIGN_DRAFT.md).

1. **CAN Pal rev A (`TJA1051T/3` + `AP3602`) G2 disqualification:** From the owner-supplied schematic baseline, Adafruit CAN Pal rev A has **shared `GND`** (zero galvanic isolation), **no automotive CAN TVS/ESD surge protection** (`NUP2105LT1G` class), **no +12 V load-dump or reverse-polarity protection**, and an **accessible `SW2` (`EG1390`) manual termination switch** (`R10`/`R11` `60 Ω` + `C1` `4.7 nF` = `120 Ω` split termination). It is restricted to the USB-powered `G1` isolated bench and is **disqualified from direct `G2` vehicle connection**.
2. **Candidate architectures evaluated in [G2_PROTECTED_DESIGN_DRAFT.md](G2_PROTECTED_DESIGN_DRAFT.md):**
   - **(A) CAN Pal rev A behind an isolated bus-side front end:** Not preferred for `G2` due to `SW2` removal/rework risk, `AP3602` charge-pump overhead, and multi-board complexity.
   - **(B) Isolated receive-only opto / digital isolator front end:** Strongest inherent TX-inhibit guarantee (no bus-side TX silicon), but requires full custom discrete automotive common-mode, unpowered high-Z, and timing validation.
   - **(C) Integrated isolated CAN transceiver (`ISO1042` / `ADM3055E` class):** Preferred `G2` candidate subject to exact variant verification (confirming passive RX remains active while TX is hardware-disabled), external `NUP2105LT1G`-class TVS, zero termination footprint, and independent human electrical review.
3. **Isolation-defeating current paths:** A second USB cable (`USB1` `CH343P` + `USB2` OTG), grounded oscilloscope probe, dual-ended cable shield, SWD/JTAG programmer, shared `GND`, or PCB creepage/clearance violation can bridge isolation. Vehicle tests require single-cable `USB2` operation with all programming/debug disconnected.
4. **Mandatory `G2` tabletop blocking checks:** Any of the following evaluates immediately to **`BLOCKED`** for Gate `G2`: missing authorized vehicle EWD (`OVL-009` UK/RHD 2011 Lexus IS250 `4GR-FSE`), accessible termination switch (`SW2` or `120 Ω` footprint), missing isolation proof, unverified hardware TX-inhibit path across boot/reset/brownout/rail loss, missing surge/load-dump protection, or unsupported/unconfirmed bus rate/CAN FD.
5. **Human electrical reviewer & owner approvals:** All reviewer roles (`Lead Automotive Electronics Reviewer`, `EMC / Transient Protection Reviewer`, `Harness & Vehicle Applicability Reviewer`, `Safety & Hardware Verification Reviewer`) remain **`OUTSTANDING — HUMAN REVIEW REQUIRED`**, and Project Owner `G2` authorization remains **`NOT GIVEN`**.

## Private evidence packet template

Store outside Git. Record case ID, gate and narrow action, unit revision, private vehicle applicability reference, schematic and harness revision, firmware and host hashes, tool versions, operator, independent reviewer, owner decision and expiry. Include calibrated instrument ID and uncertainty, expected versus observed traces, cutoff alignment, counters before/after, SQLite session and canonical digest, unknown intervals, stop reason, anomalies and disposition. Keep VIN, serial numbers, photos, backups and real captures private. Only sanitized synthetic regressions belong in the repository.

---

## SB20 · Active single-transceiver reader architecture & Gate G3 review (Proposal Only)

> **Status: DRAFT / PROPOSAL ONLY (`SB20`) — Gate `G3` UNPASSED.**
> Proposed ADR: [ADR 0004 — Active single-transceiver diagnostic reader architecture and limits](../../adr/0004-active-single-transceiver-reader-limits.md) (`Status: Proposed — Not Accepted`).
> **Changed since this section was written:** the owner chose the project's own ESP32 unit and allowed flow control for long replies. ADR 0004 (accepted 2026-12-19, design only) records this and replaces the route, service list and flow-control statements below.
> This section is an offline architecture and safety-case review only. It authorizes **no** port opens, firmware flashing, CAN transmission, vehicle connection, or gate progression. `esp32s3_passive_can` remains **permanently TX-incapable**.

### 1. Evidence Classification

| Category | Scope in SB20 | Authority / Verification State |
|---|---|---|
| **Verified Code Facts** | Offline `SB14` diagnostic model in `OpenVehicleLab.Core.Diagnostics`: `SingleRequestDiagnosticReader`, `ActiveReadPlanValidator`, `ActiveReadAllowlist`, `ActiveReadLimits`, `ActiveReadOperation`, `ActiveReadRefusalReason`, `SyntheticDiagnosticResponder`. Enforces 1 outstanding request (`RequestOutstanding`), finite bounded deadline, `MaxSingleFrameApplicationBytes = 7`, `ActiveReadAllowlist.SingleFrameMode01` (`0x01/0x00`, `0x01/0x05`, `0x01/0x0C`), independent host (`NotAllowlistedByHost`) and responder (`NotAllowlistedByResponder`) refusal, `(Responder, Service, Parameter)` and `(Responder, Service)` timeout poisoning (`PoisonedAfterTimeout`), bounded `NRC 0x78` extension (`MaxExtendedDeadline = 5 s`), fixed capacities (`MaxExchanges = 1024`, `MaxReplies = 4096`, `MaxRefusals = 1024`, `MaxRespondersPerWindow = 64`, `MaxLoggedReplyBytes = 64`), and explicit `Resynchronise()` epoch recovery. | Observed in `OpenVehicleLab.Core` source (`SB14`/`SB19` offline model) |
| **Owner-Supplied Schematic Facts** | Passive baseline (`ESP32-S3` `M0N16R8` + Adafruit CAN Pal rev A `TJA1051T/3` + `AP3602`) has `CAN1_TX`/`CAN1_S` hard-wired to `3V3` and dummy `GPIO11` `tx_io` for `G1` bench only; `SB11` (`G2`) disqualifies bare CAN Pal rev A from vehicle use and requires galvanic isolation and zero termination. | Recorded in `SAFETY_CASE.md` and `G2_PROTECTED_DESIGN_DRAFT.md`; **not** independently bench-verified on physical hardware |
| **Unverified Assumptions** | `OVL-009` UK/RHD 2011 Lexus IS250 (`4GR-FSE`) DLC pinout, accessible CAN bus(es), gateway policy, nominal bit rate, ECU addresses, P2/P2* timing ceilings, bus-load ceilings, and commercial read-only OBD interface model/certification for `G3`. | **UNVERIFIED / `Unknown`** — blocked on private `OVL-009` EWD, commercial reference selection, and independent human electrical review |

### 2. Architecture Comparison: Dedicated Active S3 Target vs Commercial Read-Only OBD Route (`G3`)

| Dimension | Commercial Read-Only OBD Interface Route (`G3` Reference Route) | Dedicated Active Single-Transceiver ESP32-S3 Target (`Vehicle D`) |
|---|---|---|
| **Separation from Passive Listener** | Physically separate commercial instrument; `esp32s3_passive_can` (`Vehicle P` / `Bench A`) stays permanently TX-incapable | Separate firmware target and isolated hardware revision (`Vehicle D`); **never** unlock `esp32s3_passive_can` or repurpose a bench generator |
| **Allowed Measurement Categories** | Documented single-frame OBD-II requests only: **Service `01`**, **`02`**, **`03`**, **`07`**, **`0A`** (subject to `OVL-009` & per-ECU bitmap verification; current `SB14` code allowlist implements only `01/00`, `01/05`, `01/0C`). **Zero** DTC clear (`0x04`), **zero** coding/write/security (`0x27`, `0x2E`, `0x31`), **zero** ISO-TP flow-control TX (`0x30`), **zero** `Send(byte[])` | Same closed single-frame allowlist (`01`/`02`/`03`/`07`/`0A` only) validated independently by both host (`ActiveReadPlanValidator`) and device (`ActiveReadAllowlist`). **Zero** `0x04`, `0x27`, `0x2E`, `0x31`, or raw-frame injection |
| **Independent Physical TX Inhibit Interlock** | Adapter-internal automotive transceiver + host-side typed plan enforcement | Mandatory independent hardware TX-enable interlock (fail-silent transceiver/gate + hardware watchdog cutoff independent of firmware) |
| **Startup and Fault Defaults** | Idle on power-up; host-commanded single operation only; no auto-reconnect or background polling on fault | Hardware TX-inhibited (recessive/silent) across boot, reset, brownout, unpowered rail, firmware hang, or loss of host; latched fault idle; manual recovery only |
| **Reference Equipment** | Commercial read-only OBD interface itself serves as the reviewed `G3` reference (paired with isolated ECU simulator first) | Requires an independent commercial read-only OBD reference instrument + isolated ECU simulator before any `G3` bench or vehicle consideration |
| **Supported Vehicle Evidence (`OVL-009`)** | `Unknown` — requires private `OVL-009` EWD confirming Classical CAN, nominal bit rate, gateway policy, and ECU support | `Unknown` — requires private `OVL-009` EWD confirming Classical CAN, nominal bit rate, gateway policy, and ECU support |

### 3. Bounded Simulator-Only Acceptance Plan (`G3` Pre-Entry)

All checks below run **offline against the synthetic simulator** (`SingleRequestDiagnosticReader` + `SyntheticDiagnosticResponder` or reviewed successor) with zero physical ports opened. Pending vehicle/protocol limits remain explicitly **`Unknown`**.

| Acceptance Case | Bounded Requirement | Verified / Expected Offline Evidence | Pending / Unverified Limit |
|---|---|---|---|
| **AC-SB20-01: One outstanding operation** | At most 1 request outstanding; response window stays open until deadline | Overlapping `TryBegin` refused with `ActiveReadRefusalReason.RequestOutstanding` | Vehicle bus P2/P2* ceiling: **`Unknown`** |
| **AC-SB20-02: Protocol-derived ceilings** | Fixed bounded capacities and single-frame limit (`<= 7` application bytes); zero silent loss | `ActiveReadLimits` (`1024` exchanges, `4096` replies, `1024` refusals, `64` responders/window, `64` logged bytes, `5 s` `MaxExtendedDeadline`); `IsComplete == false` on exhaustion | Exact vehicle bus-load & frame-rate ceiling: **`Unknown`** |
| **AC-SB20-03: Independent host & device refusal** | Host and device/responder each enforce independent allowlists and definitions | Host refuses `NotAllowlistedByHost`, `NoVerifiedDefinition`, `MultiFrameRefused`, `SupportNotDeclared`, `DeclaredUnsupported`, `UnknownResponder`, `InvalidDeadline`; responder independently refuses `NotAllowlistedByResponder` | Exact `OVL-009` per-ECU PID allowlist: **`Unknown`** |
| **AC-SB20-04: Timeout & correlation poisoning** | Deadline expiry marks exchange `Timeout`, poisons `(Responder, Service, Parameter)` & `(Responder, Service)`, bounds `NRC 0x78` | Subsequent request refused (`PoisonedAfterTimeout`) and late reply marked `AmbiguousAfterTimeout` (no value/evidence); `NRC 0x78` capped by `MaxExtendedDeadline` | Vehicle-specific `NRC 0x78` count/rate ceiling: **`Unknown`** |
| **AC-SB20-05: Loss of host** | Host disconnect, USB drop, or stalled sink cannot leave device transmitting | Device deadline expires to TX-inhibited idle; no auto-rearm; committed SQLite prefix preserved; unverified tail marked explicit | Physical hardware cutoff latency ceiling: **`Unknown`** |
| **AC-SB20-06: Manual recovery only** | Recovery from timeout poisoning or fault requires explicit operator action | Only explicit `Resynchronise()` advances `Epoch` and clears poison while `Outstanding is null`; zero automatic retry or reconnect | Operator quiet-bus verification procedure: **`Unknown`** |

### 4. Mandatory Tabletop Blocking Checks for Gate G3

Under `SB20`, **any** of the following conditions evaluates immediately to **`BLOCKED`** for Gate `G3`:

| Check ID | Tabletop Blocking Condition | Current State | G3 Disposition | Required Unblock Evidence |
|---|---|---|---|---|
| **TB-G3-01** | **Unknown protocol** — target vehicle bus protocol, Classical CAN confirmation, or nominal bit rate unverified | **Unverified (`Unknown`)** | **`BLOCKED`** | Private `OVL-009` EWD and applicability dossier |
| **TB-G3-02** | **Undocumented limits** — bus-load ceiling, P2/P2* timeout, or hardware cutoff timing limits missing or assumed | **Unverified (`Unknown`)** | **`BLOCKED`** | Reviewed protocol timing budget and hardware fault-envelope limits |
| **TB-G3-03** | **Invalid identity** — target ECU identity unknown/inferred or device/firmware identity unverified | **Unverified** | **`BLOCKED`** | Explicit `ResponderId` configuration and verified device/firmware manifest |
| **TB-G3-04** | **Unsafe / write operation** — any `0x04` (DTC clear), `0x27`/`0x2E`/`0x31`, ISO-TP flow-control TX, or arbitrary `Send(byte[])` present | **Prohibited** | **`BLOCKED`** | Closed single-frame `01`/`02`/`03`/`07`/`0A` allowlist verified on both host and device |
| **TB-G3-05** | **Absent commercial reference** — no reviewed commercial read-only OBD interface available for independent comparison | **Absent** | **`BLOCKED`** | Identified, reviewed commercial read-only OBD reference instrument |
| **TB-G3-06** | **Unsuccessful cutoff** — physical TX-inhibit interlock fails to hold recessive/silent across boot, reset, brownout, fault, or loss of host | **Unverified** | **`BLOCKED`** | Independent oscilloscope/logic-analyzer cutoff proof on isolated bench |

### 5. SB20 Human Reviewer & Owner Sign-Off Ledger (Strictly Blank)

| Role | Scope | Name / Credentials | Date | Decision / Status |
|---|---|---|---|---|
| **Lead Automotive Electronics Reviewer** | Physical TX-inhibit interlock, isolation, startup/fault defaults | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Safety & Hardware Verification Reviewer** | Bounded simulator acceptance evidence, cutoff proof, commercial reference comparison | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | `ADR 0004` decision (Option A vs Option B) and any future `G3` authorization | — | — | **`NOT GIVEN`** |

---

## SB12 · Bounded Gate G1 Decision Packet (Draft — Gate G1 UNPASSED)

> **Status: DRAFT (`SB12`) — Gate `G1` UNPASSED.**
> Normative checkpoint mapping: [OVL-007-G1-BENCH-CHECKPOINT.md](../../tasks/OVL-007-G1-BENCH-CHECKPOINT.md) (`DRAFT, NOT APPROVED`, Item #16 `NOT GIVEN`).
> Staged approval rules: [G1_STAGED_APPROVALS_PROPOSAL.md](../G1_STAGED_APPROVALS_PROPOSAL.md) (`Proposal, not authorization`).
> This decision packet authorizes **no** port opens, board power-on, firmware flashing, CAN transmission, or vehicle connection.

### 1. Evidence Classification

| Category | Scope in SB12 | Authority / Verification State |
|---|---|---|
| **Verified Code Facts** | Offline `SB10` load/soak pipeline (`PassiveCanCaptureWorkflow` + `SqliteSessionStore` + `PassiveCanMonitorController`) achieved `0` drops over `12,000` nominal frames (`127.16–198.65 ms` stop) and `4,000` burst frames @ `2,000 fps` (`21.35–513.65 ms` stop), bounded `64`-entry ring overload accounting (`< 912 ms` stop), and mid-stream `IOException` disconnect prefix preservation with explicit unknown tail (`61.79–106.94 ms`). Offline preflight tools (`hw-preflight.ps1`, `flash-bench.ps1`, `artifact-policy.ps1`) enforce separate `identify`/`backup`/`write` approvals, schema-2 manifest, and `< 24 h` expiry. | Observed in `SB10` (`SB10_LOAD_REPORT.md`) and `SB06` offline tools; **software baselines only, never physical proof** |
| **Owner-Supplied Schematic & Inventory Facts** | Owner reports an `ESP32-S3` `N16R8` dual USB-C board (`CH343P` bridge), a plain `ESP32` board, and **only one** Adafruit CAN Pal rev A (`TJA1051T/3` + `AP3602`, `SW2` `120 Ω` termination). Node A passive wiring ties `TX->3V3`, `SLNT->3V3`, `RX->GPIO4`. | Owner-stated / schematic baseline; **not** machine-verified (`flash_id` unrun) and **missing** second transceiver |
| **Unverified Assumptions** | Physical USB-Serial/JTAG enumeration/disconnect behaviour on Windows, Node B exact `esp32` chip/port identity, actual Node A flash/PSRAM size, ESP-IDF `v5.2.7` manifest & SHA-256 artifacts, and independent Item #12 instrument availability. | **UNVERIFIED** — blocked until staged `identify` -> `backup` -> `write` -> `bench-observe` execution under explicit owner approval |

### 2. Staged Decision Sequence & Single-CAN-Pal Resolution

1. **Staged Decomposition (`identify` -> `backup` -> `write` -> `bench-observe`):** All 16 items in [OVL-007-G1-BENCH-CHECKPOINT.md](../../tasks/OVL-007-G1-BENCH-CHECKPOINT.md) are mapped to `identify` (`S1`), `backup` (`S2a`), `write` (`S2b`), and `bench-observe` (`S2c`/`S3`) with exact prerequisites, named reviewer roles, exact equipment, and expected non-Git artifacts.
2. **Single-CAN-Pal Inventory Constraint:** Because only **one** Adafruit CAN Pal exists, Item #5 (`Transceiver and wiring (Node B)`) cannot be satisfied as originally drafted. Before leaving `G0`, the owner must select and revise the checkpoint for either:
   - **Option A:** A reviewed second `3.3 V` CAN transceiver wired to plain `esp32` Node B (`SLNT->GND`, `TX->GPIO5`, `RX->GPIO4`, `120 Ω` ON), OR
   - **Option B:** An independently sourced, reviewed commercial USB-CAN traffic instrument capable of a controlled `NO_ACK` `500 kbit/s` Classical CAN stream (`120 Ω` ON), revising Items #2, #5, #6, #7, and #8.
   - Without Option A or Option B, `G1` remains **`BLOCKED`** at `G0`.
3. **Item #12 Independent TX-Silence Proof:** Minimum = 3.3 V-safe **logic analyzer** on Node A `TXD` (`TX` pin, `3V3`) + `RXD` (`GPIO4`, decoded at `500 kbit/s`) + `GND` (note: proves logic silence only, not differential bus levels). Preferred = **2+ / 3-channel oscilloscope** on `CANH`, `CANL`, and Node A `TXD` with ground clips on **`GND` only**.

### 3. Observation Intervals, Thresholds, Stop Rules & Evidence Custody

- **Matched Interval & Attribution:** Define a synchronized window `[T_start, T_end]` (nominal `5 s` @ `500 kbit/s`, plus idle-boot pre-window and teardown post-window) correlating Node A SQLite frames, Node B / commercial reference TX log, and Item #12 waveform capture on 11-bit/29-bit IDs, DLC, payload bytes, order, and counts.
- **Thresholds (with `SB10` Disclaimer):** `SB10` metrics (`0` loss over `12,000` nominal / `4,000` burst frames, `< 3,000 ms` stop latency, `61.79–106.94 ms` disconnect handling) are **offline synthetic software baselines only**, never physical proof. Physical `G1` pass requires `rx_missed == 0`, `dropped_ring_frames == 0`, `0` unexplained losses, `CompletenessStatus.Complete`, `< 3,000 ms` clean stop, and Item #12 TX silence; Item #14 disconnect requires preserved prefix, `CompletenessStatus != Complete`, explicit unknown tail, and zero leaked COM handles.
- **Stop Rules & Incident Template:** Immediate USB de-power and local quarantine on any Node A TX/ACK/error bit, idle `OVL-WIRE-1` frame, SHA-256/flash-size mismatch, `CANH–CANL` outside `58–63 Ω`, `rx_missed > 0`, `dropped_ring_frames > 0`, thermal/power fault, or host handle leak. Unsuccessful runs are logged using the `BENCH-G1-INC` template in the **local non-Git workspace** (labelled `BENCH-G1`, never `vehicle`, with zero private paths, serials, captures, or VINs in Git).

### 4. Mandatory Tabletop Blocking Checks for Gate G1

Under `SB12`, **any** of the following conditions evaluates immediately to **`BLOCKED`** (preserving `G0` only; `G1` remains **UNPASSED**):

| Check ID | Tabletop Blocking Condition | Current State | G1 Disposition | Failed Prerequisite |
|---|---|---|---|---|
| **TB-G1-01** | **Missing independent observer** — no logic analyzer or oscilloscope capture for Item #12 | **Unverified / Absent** | **`BLOCKED`** | Checkpoint Item #12 |
| **TB-G1-02** | **Wrong firmware SHA-256** — manifest mismatch, stale commit, or pre-flash re-hash mismatch | **Unverified** | **`BLOCKED`** | Checkpoint Items #7 & #8 |
| **TB-G1-03** | **Interrupted USB** — unexpected drop in nominal run, or Item #14 disconnect that loses prefix, omits unknown tail, emits silent `Complete`, or leaks host handle | **Unverified** | **`BLOCKED`** | Checkpoint Items #13 & #14 |
| **TB-G1-04** | **Unverified Node B** — unconfirmed `esp32` chip/port, missing second transceiver with only 1 CAN Pal, or unrevised Option B commercial source | **Unverified** | **`BLOCKED`** | Checkpoint Items #2 & #5 |

### 5. SB12 Human Reviewer & Owner Sign-Off Ledger (Strictly Blank)

| Role | Scope | Name / Credentials | Date | Decision / Status |
|---|---|---|---|---|
| **Hardware & Bench Verification Reviewer** | Items #1, #2, #6, #9 (`identify` & `backup`) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Lead Automotive Electronics Reviewer** | Items #4, #5 (wiring, `TX->3V3`, `SLNT->3V3`, Option A/B topology) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Firmware & Build Reviewer** | Items #7, #8, #10 (`write` manifest, SHA-256, offsets) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Independent Hardware / Bench Reviewer** | Item #12 (logic analyzer / oscilloscope TX-silence proof) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Host Software & Evidence Reviewer** | Items #3, #11, #14, #15 (ports, idle boot, disconnect, non-Git custody) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Safety & Hardware Verification Reviewer** | Item #13 (`bench-observe` pass/stop reconciliation) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | Item #16 (per-stage expiring authorizations & any `G1` decision) | — | — | **`NOT GIVEN`** |
