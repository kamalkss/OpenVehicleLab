# SB11 · Gate G2 Protected One-Channel Vehicle Design Evaluation (Draft)

[Safety case](SAFETY_CASE.md) · [SB11 task](tasks/SB11.md) · [Reference comparison](HANDOFF.md) · [Gate authority](../../SAFETY.md)

> **Status: DRAFT / PROPOSAL ONLY — Gate G2 UNPASSED.**
> This document is an offline engineering evaluation for task `SB11`. It is **not** a schematic approval, wiring diagram, part selection order, or test authorization. Every human electrical reviewer cell remains **`OUTSTANDING — HUMAN REVIEW REQUIRED`**, and every owner approval remains **`NOT GIVEN`**. Zero physical tests, port opens, or vehicle connections are authorized by this draft.

## 0. Evidence Classification

| Category | Scope in This Document | Authority |
|---|---|---|
| **Verified Code Facts** | Software physical-open denial (`OpenAuthorizer`, `PhysicalOpenGate`, `open-authorization.v1.json` outside Git, `G2Reserved` scope ungranted) and WPF physical-mode lock documented in [SAFETY.md](../../SAFETY.md) and [REVIEW.md](REVIEW.md) | Observed in tracked repository docs/contracts |
| **Owner-Supplied Schematic Facts** | `ESP32-S3-WROOM-1` (`M0N16R8`) dual USB-C (`USB2` OTG on `GPIO19`/`GPIO20`, `USB1` `CH343P` on `GPIO43`/`GPIO44`), `GPIO4` -> `CAN1_RX`, `GPIO11` unconnected dummy `tx_io`, Adafruit CAN Pal rev A (`TJA1051T/3` + `IC3` `AP3602` charge pump, `SW2` `EG1390` split termination `R10`/`R11` `60 Ω` + `C1` `4.7 nF` = `120 Ω`, `JP2` `CAN1_TX` and `CAN1_S` hard-wired to `3V3`) | Recorded in `SB_WAVE2_TO_WAVE7_HARNESS_PLAN.md` §2.1–2.4; **not** independently bench-verified on physical hardware |
| **Unverified Assumptions** | UK/RHD 2011 Lexus IS250 (`4GR-FSE`) DLC pinout, accessible CAN bus(es), gateway policy, nominal bit rate, bus capacitance margin, exact replacement component datasheet limits, PCB creepage/clearance, and enclosure thermal/vibration margins | **UNVERIFIED** — blocked on `OVL-009` private EWD and independent human electrical review |

---

## 1. Adafruit CAN Pal rev A (`TJA1051T/3` + `AP3602`) — G2 Disqualification Findings

Based on the owner-supplied CAN Pal rev A schematic baseline, the bare breakout is **disqualified from direct `G2` vehicle connection** and is restricted to the USB-powered `G1` isolated bench only:

1. **Shared `GND` (Zero Galvanic Isolation):** Bus-side reference and host-side `3V3`/`GND` share a single ground net. Direct vehicle connection creates a conductive ground-loop and fault-current path between the vehicle chassis/CAN bus and the host PC over USB.
2. **Missing Automotive CAN TVS / ESD Surge Protection:** No dedicated automotive CAN bus transient suppressor (`NUP2105LT1G` class or equivalent low-capacitance bidirectional CAN TVS array) is fitted on `CANH`/`CANL` at the connector boundary.
3. **Missing +12 V Load-Dump and Reverse-Polarity Protection:** `IC3` (`AP3602`) generates `5.0 V` from `3.3 V` for `TJA1051T/3` pin 3 (`+5V`), with no +12 V / +24 V automotive load-dump clamping, reverse-battery protection, or connector-side fault current limiting.
4. **Accessible `SW2` Manual Termination Switch Hazard:** `SW2` (`EG1390`) switches a split `120 Ω` termination (`R10` `60 Ω` + `R11` `60 Ω` with `C1` `4.7 nF` center-tap to `GND`). An accessible manual switch can inadvertently add an illegal third `120 Ω` termination stub to a pre-terminated vehicle bus (`60 Ω` nominal drops toward `40 Ω`), risking bus reflection, transceiver overcurrent, or communication faults.

---

## 2. Current Paths That Can Defeat Isolation

Isolation between the host PC / `ESP32-S3` domain and the vehicle CAN bus domain fails if **any** unintended conductive, capacitive, or fault path bridges the barrier:

| Potential Bypass Path | Mechanism | Required Design / Operational Control |
|---|---|---|
| **Second USB cable (`USB1` `CH343P` + `USB2` OTG)** | Connecting `USB1` (UART0 logs) and `USB2` (data) simultaneously—or connecting any programmer/debugger while the bus side is attached—can bridge grounds or inject PC earth reference | Disconnect from vehicle completely for all programming, flashing, and UART debug; single host cable only on `USB2` during authorized observation |
| **Grounded oscilloscope / bench instrument** | A mains-earth-referenced scope probe ground clip attached to the bus domain ties vehicle reference to PC/mains earth | Use differential isolated probes or battery-powered/isolated instrumentation only under reviewed test setup |
| **Cable shield / drain wire** | Bonding a harness shield at both the vehicle side and the host/PC USB shell creates a parallel ground loop bypassing the isolator | Review shield termination strategy explicitly; terminate at one reviewed domain only (or leave unbridged per EWD/reviewer) |
| **Shared `GND` or unisolated DC/DC return** | Using CAN Pal rev A without an isolated bus-side power and signal barrier, or tying `GND1` and `GND2` on a carrier board | Enforce split ground planes (`GND_HOST` vs `GND_BUS`) with zero copper, mounting-hole, or test-clip bridges |
| **Creepage / clearance / solder-bridge violation** | Insufficient PCB spacing across the isolation moat, flux residue, or loose jumper/breadboard wiring | Rigid custom or reviewed carrier PCB in an insulated enclosure; no breadboards or loose jumper wires on the vehicle |
| **Unpowered or mis-referenced bus-side rail** | Bus-side isolator output or transceiver powered from vehicle `VBAT` without isolation, or floating bus-side logic rail during host brownout | Host-USB-fed isolated DC/DC supply with defined startup, brownout, and unpowered high-impedance bus-side behavior |

---

## 3. Candidate Architecture Comparison (`Option A` vs `Option B` vs `Option C`)

All three options keep the `ESP32-S3` (`M0N16R8`) on the **host USB domain** and enforce **classical CAN passive receive-only** operation (`G2`). No part selection or procurement is approved here.

| Evaluation Dimension | Option (A): Retain CAN Pal rev A (`TJA1051T/3` + `AP3602`) Behind Isolated Bus-Side Front End | Option (B): Isolated Receive-Only Opto / Digital Isolator Front End | Option (C): Integrated Isolated CAN Transceiver (`ISO1042` / `ADM3055E` Class) |
|---|---|---|---|
| **Topology Summary** | Host `ESP32-S3` <-> digital isolator + isolated `3.3 V` DC/DC <-> bus-side CAN Pal rev A (`TXD` & `S` tied to bus-side `3V3`, `SW2` physically removed/disabled) + external TVS/protection | Host `ESP32-S3` <-> high-speed optocoupler or digital isolator + isolated bus-side supply <-> discrete receive-only differential comparator / RX-only bus receiver (no TX driver silicon on bus side) + external TVS/protection | Host `ESP32-S3` <-> `ISO1042` (requires external isolated DC/DC) or `ADM3055E` class (integrated isolated DC/DC) with `TXD` hard-tied recessive (`VIO`) and `STB`/`SILENT` hard-tied disabled + external TVS/protection |
| **Galvanic Isolation** | Achievable only via added external digital isolator + isolated DC/DC; CAN Pal rev A itself provides **zero** isolation | Achievable via optocoupler/digital isolator + isolated DC/DC | Native reinforced/basic isolation barrier inside package (rated `2.5–5 kVrms` class depending on exact part/package) |
| **TX Inhibit / Fail-Silent Integrity** | `TJA1051T/3` has internal TX driver silicon; silence relies on hard-wiring `TXD` and `S` to bus-side `3V3` and removing MCU TX path | **Strongest passive guarantee:** no CAN dominant driver stage exists on the bus side | Internal TX driver silicon exists; silence relies on hard-tying `TXD` recessive and enable/standby pin per exact datasheet (and checking `STB` does not suppress RX) |
| **Unpowered Bus Loading & Common-Mode** | `TJA1051T/3` unpowered high-Z behavior and `±30 V` bus fault rating; `AP3602` charge pump adds startup current/noise risk on bus side | Discrete receiver must be specifically engineered for automotive common-mode (`-12 V` to `+12 V` / `±30 V`), low differential capacitance, and unpowered high-Z | Purpose-built automotive CAN bus pins (`±58 V` to `±70 V` bus fault class on `ISO1042` / `ADM3055E` family), defined unpowered high-Z, controlled slew/ESD |
| **Termination Hazard (`SW2`)** | **High risk unless `SW2`, `R10`, `R11`, `C1` are physically desoldered/removed** and verified open | Zero termination footprint if omitted from custom front-end PCB | Zero termination footprint if omitted from custom carrier PCB |
| **Complexity & Failure Surface** | Highest part count & carrier complexity (`AP3602` + `TJA1051T/3` + external isolator + external DC/DC + external TVS + rework) | High analog design burden (matching propagation delay, symmetry, common-mode rejection, hysteresis, and unpowered leakage across temperature) | Lowest part count and cleanest layout (`ADM3055E` class integrates DC/DC; `ISO1042` needs external isolated DC/DC) |
| **Preliminary Engineering Assessment** | **Not preferred for G2** due to `SW2` rework hazard, `AP3602` charge-pump overhead, and multi-board mechanical risk | **Viable only** if a qualified electrical engineer designs and validates the discrete differential receiver across full automotive common-mode and timing budgets | **Preferred G2 candidate** subject to exact variant selection (confirming receive-only / silent behavior without suppressing RX), external TVS, and human electrical review |

---

## 4. Unified Quantitative Fault & Hazard Table

Every row below requires a numerical limit or unambiguous state, a verification method, and a named human electrical reviewer role. **All reviewer statuses are `OUTSTANDING — HUMAN REVIEW REQUIRED`.**

| Hazard ID | Fault / Hazard & Consequence | Option (A) | Option (B) | Option (C) | Required Numerical Limit or Unambiguous State | Verification Method | Named Human Electrical Reviewer Role | Reviewer Status |
|---|---|---|---|---|---|---|---|---|
| **H-G2-01** | **Galvanic isolation breach / PC-to-vehicle ground loop** causing fault current or chassis potential shift | Requires external isolator + isolated DC/DC; bare CAN Pal rev A **FAILS** (shared `GND`) | Requires opto/digital isolator + isolated DC/DC | Integrated barrier (`ISO1042`/`ADM3055E` class) + isolated DC/DC | Withstand `>= 2,500 Vrms` (1 min) or `>= 5,000 Vrms` reinforced per selected isolator class; working voltage `>= 50 V DC` continuous; DC isolation resistance `>= 100 MΩ` at `500 V DC`; creepage/clearance `>= 4.0 mm` (basic) / `>= 8.0 mm` (reinforced) across moat | Schematic/PCB layout creepage & clearance audit + hi-pot / insulation resistance test on unpopulated/assembled barrier | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-02** | **Isolation-defeating accessory or shield path** (`USB1` `CH343P`, grounded scope, programmer, shield) | Same operational & harness risk | Same operational & harness risk | Same operational & harness risk | **Zero** conductive continuity (`> 10 MΩ`) between `GND_BUS` and `GND_HOST`/USB shell/enclosure under all authorized operating accessories | Pin-by-pin continuity check with all authorized cables/accessories attached; operational checklist prohibiting `USB1`/JTAG connection on vehicle | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-03** | **Inadvertent CAN TX / dominant bit / ACK / error frame** during boot, reset, brownout, or firmware fault | Relies on `TXD=3V3` & `S=3V3` on bus side; `GPIO11` unconnected on host | **Zero** TX driver on bus side (inherent) | Relies on `TXD=VIO` & silent/enable pin on bus side (must verify `STB` does not kill RX) | **0 dominant bits**, **0 ACKs**, **0 error frames** attributable to UUT across power-up, reset, brownout (`0 V <-> 5 V` / `3.3 V`), and host USB loss; MCU TX path **physically absent** across isolation barrier | Bench fault-injection across idle, boot, reset, rail ramp/brownout, and forced disconnect with independent oscilloscope/logic analyzer on `CANH`/`CANL` | **Safety & Hardware Verification Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-04** | **Illegal vehicle bus termination** (`120 Ω` stub collapsing bus impedance) | **FAILS unless `SW2` (`EG1390`), `R10`, `R11`, `C1` are physically removed** | Pass if termination footprint omitted | Pass if termination footprint omitted | **No termination switch or `120 Ω` footprint** on vehicle unit; differential DC resistance `CANH`-`CANL` `>= 10 kΩ` (target `>= 20 kΩ`–`100 kΩ` per transceiver input spec) powered and unpowered | Visual/BOM inspection (no `SW2` / `R10` / `R11` / `C1`) + LCR/DMM differential impedance measurement powered and unpowered | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-05** | **Unpowered or brownout bus loading / leakage** dragging down vehicle CAN levels | `TJA1051T/3` unpowered high-Z; `AP3602` must not back-feed | Discrete front-end must guarantee high-Z unpowered | `ISO1042`/`ADM3055E` unpowered high-Z | Unpowered bus leakage current `<= 10 µA` per pin at `0 V` to `5 V` (or exact datasheet limit); added bus capacitance `<= 50 pF` total (transceiver + TVS + stub) | Bench measurement of `CANH`/`CANL` leakage and capacitance with host USB unplugged and with host brownout | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-06** | **Automotive ESD & surge transients** on `CANH`/`CANL` | Bare CAN Pal rev A **FAILS** (no TVS); requires external `NUP2105LT1G`-class TVS | Requires external `NUP2105LT1G`-class TVS | Requires external `NUP2105LT1G`-class TVS coordinated with transceiver | Contact ESD `>= ±8 kV`, air ESD `>= ±15 kV` (IEC 61000-4-2 / ISO 10605 target); low-capacitance TVS (`<= 30 pF` per line, breakdown `>= 24 V`–`27 V` standoff) coordinated below transceiver abs-max | Component datasheet coordination review + bench ESD/surge compliance check (or accredited test evidence) | **EMC / Transient Protection Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-07** | **+12 V / +24 V short-to-battery, reverse polarity, or load-dump exposure** | Bare CAN Pal rev A **FAILS** (`AP3602`/`TJA1051T/3` unprotected) | Discrete front-end needs `±40 V`+ survival | `ISO1042`/`ADM3055E` bus pins rated `±58 V` to `±70 V` class; no `VBAT` wire in harness | **Zero** vehicle `VBAT` conductor populated in passive harness; bus pins survive `±40 V` DC continuous / ISO 7637-2 / ISO 16750-2 reviewer-defined transient envelope without fire, smoke, or host damage | Harness pin-population audit (no `VBAT` pin) + datasheet abs-max vs transient coordination review | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-08** | **Wrong connector, reversed orientation, or stub length / capacitance violation** | Same harness requirement | Same harness requirement | Same harness requirement | Keyed mating connector matching `OVL-009` EWD; **only reviewed `CANH`, `CANL`, and reviewed reference (if applicable) populated**; stub length `<= 0.3 m` (ISO 11898-2) | Pin-by-pin harness continuity & keying check from both ends against authorized `OVL-009` EWD | **Harness & Vehicle Applicability Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-09** | **Propagation delay / bit-rate distortion** causing missed or corrupted RX frames | `AP3602` + isolator + `TJA1051T/3` loop delay budget | Opto/isolator + comparator delay & skew budget | Integrated isolator + transceiver loop delay budget | Total RX loop propagation delay `<= 250 ns` (for `500 kbps` Classical CAN, `2,000 ns` bit time) with pulse-width distortion within reviewer-defined sample-point margin | Bench timing measurement at `500 kbps` (and target EWD rate) with independent CAN generator | **Safety & Hardware Verification Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| **H-G2-10** | **Thermal / enclosure / vibration fault** in stationary vehicle test | Multi-board stack increases mechanical risk | Custom PCB + enclosure | Single compact PCB + strain-relieved enclosure | Operating ambient `0 °C` to `+50 °C` stationary test envelope; isolated DC/DC & transceiver junction temp `<= 85 °C` (derated); strain-relieved, insulated enclosure | Thermal soak check on bench + mechanical strain-relief and enclosure inspection | **Lead Automotive Electronics Reviewer** | `OUTSTANDING — HUMAN REVIEW REQUIRED` |

---

## 5. Mandatory Tabletop Blocking Checks for Gate G2

Under `SB11`, **any** of the following conditions evaluates immediately to **`BLOCKED`** for Gate `G2`. Software passing tests (`G0`) or bench tests (`G1`) cannot override these blocks.

| Check ID | Tabletop Blocking Condition | Current State | G2 Disposition | Required Unblock Evidence |
|---|---|---|---|---|
| **TB-G2-01** | **Missing authorized vehicle EWD (`OVL-009`)** — UK/RHD 2011 Lexus IS250 (`4GR-FSE`) wiring diagram, DLC pinout, gateway policy, and nominal bit rate are not privately verified | **Absent / Unverified** | **`BLOCKED`** | Private `OVL-009` applicability dossier with exact EWD reference, mating connector keying, pinout, and bus bit rate |
| **TB-G2-02** | **Accessible termination switch** — `SW2` (`EG1390`) or any user-switchable `120 Ω` termination footprint present on the vehicle unit | **Present on CAN Pal rev A (`SW2`)** | **`BLOCKED`** | Vehicle PCB/front-end with **zero** termination footprint and measured differential impedance `>= 10 kΩ` |
| **TB-G2-03** | **Missing isolation proof** — no verified galvanic isolation barrier across power, signal, shield, and accessories (e.g., bare CAN Pal rev A shared `GND` or `USB1` connected) | **Missing on CAN Pal rev A** | **`BLOCKED`** | Reviewed isolated schematic, creepage/clearance audit, and passing hi-pot / continuity evidence with all accessories |
| **TB-G2-04** | **Unverified TX inhibit path** — no independent bench proof of zero dominant bits/ACK/error frames across boot, reset, brownout, and rail loss on the exact G2 build | **Unverified on G2 revision** | **`BLOCKED`** | Independent oscilloscope/logic-analyzer trace on the exact G2 hardware revision across all power/reset transitions |
| **TB-G2-05** | **Missing automotive surge / load-dump protection** — no `NUP2105LT1G`-class TVS or +12 V fault coordination | **Missing on CAN Pal rev A** | **`BLOCKED`** | Reviewed connector-side TVS + fault-coordination evidence and harness audit confirming zero `VBAT` population |
| **TB-G2-06** | **Unsupported network / CAN FD / unknown bit rate** — target bus uses CAN FD or unconfirmed rate | **Unverified** | **`BLOCKED`** | `OVL-009` EWD confirmation of Classical CAN and exact nominal bit rate; no rate scanning permitted |

---

## 6. Human Electrical Reviewer & Owner Sign-Off Ledger (Strictly Blank)

| Role | Scope | Name / Credentials | Date | Decision / Status |
|---|---|---|---|---|
| **Lead Automotive Electronics Reviewer** | Schematic, isolation barrier, termination removal, unpowered loading, `VBAT` fault coordination | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **EMC / Transient Protection Reviewer** | `NUP2105LT1G`-class TVS coordination, ESD/surge envelope | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Harness & Vehicle Applicability Reviewer** | Private `OVL-009` EWD match, connector keying, pin continuity, stub length | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Safety & Hardware Verification Reviewer** | Independent bench TX-inhibit proof across boot/reset/brownout/rail loss | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | Gate `G2` entry authorization (stationary, time-bounded passive observation only) | — | — | **`NOT GIVEN`** |
