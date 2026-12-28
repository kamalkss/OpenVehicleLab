# OVL-007 G1 Bench — Passive CAN Approval Checkpoint (DRAFT, NOT APPROVED)

- **Status:** DRAFT for owner review. Nothing in this document is approved. No port has been opened, no board flashed, no transceiver powered by this project's software.
- **Scope:** Gate `G1` isolated 2-node desktop CAN bench only. **No vehicle. No OBD-II connector. No G2–G5 activity.**
- **Modelled on:** [OVL-006H-B.md](OVL-006H-B.md) (the synthetic-firmware checkpoint). That checkpoint does **not** cover this firmware: it excluded any CAN transceiver and any TWAI initialization. This one is the equivalent for `esp32s3_passive_can` and `esp32_bench_can_generator`.
- **Sources:** [SAFETY.md](../SAFETY.md), [G1_BENCH_TJA1051T3_GUIDE.md](../hardware/G1_BENCH_TJA1051T3_GUIDE.md), [OVL-007-G1 summary](../implementation/OVL-007-G1/00_SUMMARY_AND_VERIFICATION.md).

## Physical safety boundary

- Bench power comes from USB only. No external supply, no battery, no OBD pin 16 (+12 V) anywhere on the bench.
- The bench bus carries two 120 Ω terminators and is never connected to any vehicle.
- `esp32_bench_can_generator` is bench-only and must never be connected to a vehicle.
- Stop and return to a de-powered state on any unexpected controller error, power fault, smell/heat, cable problem or unexpected frame (SAFETY.md). No indefinite retry, no automatic re-arm.

## Checkpoint items (owner fills the Status column; every item must be CONFIRMED before power-on or flashing)

> **SB12 Staged Revision Notice (DRAFT, NOT APPROVED):** Per [SAFETY_CASE.md](../hardware/single-bus/SAFETY_CASE.md) and [G1_STAGED_APPROVALS_PROPOSAL.md](../hardware/G1_STAGED_APPROVALS_PROPOSAL.md), the monolithic pre-power checkpoint is decomposed into staged, expiring decisions: **`identify`** (`S1`) -> **`backup`** (`S2a`) -> **`write`** (`S2b`) -> **`bench-observe`** (`S2c`/`S3`), preceded by offline `G0` dossier review (`S0`). Every `Status` cell below remains unapproved (`PARTIAL`, `OUTSTANDING`, `DRAFT`, or `NOT GIVEN`).

| # | Item | Required evidence | Staged phase | Exact prerequisites | Named reviewer role | Exact equipment | Expected artifact | Status |
|---|---|---|---|---|---|---|---|---|
| 1 | **Node A board and module identity** (ESP32-S3) | Photos of PCB silkscreen/revision and module shield marking; product listing or schematic; physical flash/PSRAM size. Owner states the module is **N16R8** (16 MB quad flash + 8 MB octal PSRAM) on a dual USB-C board with a CH343P bridge, and the module marking in the supplied photo is consistent with that. Proof still requires a read-only `flash_id` after approval; the build assumes 16 MB / DIO / 80 MHz. GPIO35–37 (octal PSRAM) must never be used. | `identify` (`S1`) | `S0` offline dossier complete; Item #16 `identify` scope approved; Item #3 Node A port isolated | Hardware & Bench Verification Reviewer | ESP32-S3 dual USB-C board (Node A), USB-C data cable, camera/caliper | Private PCB/shield photos + read-only `esptool flash_id` output (local non-Git) | PARTIAL (owner-stated, not machine-verified) |
| 2 | **Node B identity** | Exact chip. The generator builds for plain `esp32`, which has no native USB Serial/JTAG; confirm how it is flashed (UART bridge COM port) and that it is not confused with Node A. *(If replaced by a commercial USB-CAN instrument under Option B, requires explicit checkpoint revision.)* | `identify` (`S1`) | `S0` offline dossier complete; Item #16 `identify` scope approved; Node A disconnected or physically labelled distinct | Hardware & Bench Verification Reviewer | Plain `esp32` board (Node B) + USB-UART cable (or reviewed commercial USB-CAN instrument per Option B) | Private board/chip photo + read-only `esptool flash_id` output or instrument model/serial record (local non-Git) | OUTSTANDING |
| 3 | **Ports** | Node A native USB Serial/JTAG = binary endpoint (COM5 previously observed, `VID_303A&PID_1001&MI_00`). UART0 CH343 (COM6) = logs only, never the `ovl` endpoint. Record Node B's port separately. | `identify` (`S1`) | `S0` PnP inventory check; Node A and Node B labelled before plug-in | Host Software & Evidence Reviewer | Windows host PC, USB-C cables, read-only PnP enumeration (`hw-preflight.ps1`) | PnP device/VID/PID/serial/COM port mapping table (local non-Git) | PARTIAL (Node A seen read-only earlier) |
| 4 | **Transceiver identity and wiring (Node A)** | Owner's transceiver is an **Adafruit CAN Pal (TJA1051T/3)** breakout (3.3 V Vcc with onboard charge pump, pins Vcc/GND/RX/TX/SLNT/CANH/CANL, built-in termination switch). Wiring photographed: Vcc→3V3, GND common, RX→GPIO4, **TX→3V3, SLNT→3V3** (never to a GPIO), termination switch ON. The 7 header holes must be soldered first. | `identify` (`S1`, unpowered pre-check before `bench-observe`) | Item #1 confirmed; 7-pin header soldered; all USB power disconnected | Lead Automotive Electronics Reviewer | Adafruit CAN Pal rev A (`TJA1051T/3`), soldered 7-pin header, jumper harness, twisted pair | Unpowered wiring photos showing `TX->3V3`, `SLNT->3V3`, `RX->GPIO4`, `SW2=ON` (local non-Git) | OUTSTANDING |
| 5 | **Transceiver and wiring (Node B)** | A second transceiver (second CAN Pal or another 3.3 V-compatible part): Vcc→3V3, TX→GPIO5, RX→GPIO4, SLNT→GND, termination ON; CANH/CANL/GND to the bench bus. **Inventory constraint:** Owner currently holds only **one** CAN Pal; see Alternate Node B Topology section below (requires explicit checkpoint revision). | `identify` (`S1`, unpowered pre-check before `bench-observe`) | Item #2 confirmed; explicit checkpoint revision if using alternate transceiver or commercial USB-CAN source | Lead Automotive Electronics Reviewer | Option A: Second 3.3 V CAN transceiver (`SLNT->GND`, `TX->GPIO5`, `RX->GPIO4`, `120 Ω` ON); OR Option B: Commercial USB-CAN instrument (`120 Ω` ON) | Revised Item #5 wiring record + unpowered photos (local non-Git) | OUTSTANDING |
| 6 | **Power-off continuity** | Multimeter, all power off, both termination switches ON: CANH–CANL 58–63 Ω (about 120 Ω with only one board's switch ON); no short among 5V0, 3V3, GND, CANH, CANL. Record readings. | `identify` (`S1`, unpowered gate before any bus power) | Items #4 and #5 wired; all USB cables disconnected | Hardware & Bench Verification Reviewer | Digital multimeter (all power OFF), Node A + Node B + twisted-pair bench bus | Multimeter resistance & continuity log (`58–63 Ω` CANH–CANL, no rail/bus shorts; local non-Git) | OUTSTANDING |
| 7 | **Firmware artifacts** | Build both apps from a recorded commit on ESP-IDF v5.2.7 (owner decision 2026-12-18). Record commit, workflow/build id, and SHA-256 of bootloader, partition table and app for each. Re-hash the local files immediately before flashing. *(Under Option B, only Node A `esp32s3_passive_can` is built/hashed.)* | `write` (`S2b`, manifest prepared in `S0`) | `S0` no-TX guard (`check-no-tx.ps1`) pass; ESP-IDF v5.2.7 clean build; schema-2 manifest | Firmware & Build Reviewer | Offline build host, ESP-IDF v5.2.7, `hw-preflight.ps1` | Schema-2 firmware manifest + SHA-256 digest log for bootloader, partition table, app, `sdkconfig` (local non-Git) | OUTSTANDING |
| 8 | **Flash configuration** | Target `esp32s3` (Node A) / `esp32` (Node B), flash size/mode/freq matching item 1. Mismatch stops the experiment. | `write` (`S2b`) | Items #1, #2, #7, and #9 (`backup`) complete; `partition-table.bin` verified against identified flash size | Firmware & Build Reviewer | `hw-preflight.ps1`, `flash-bench.ps1` (with valid `write` approval JSON) | Verified target/offset/capacity preflight log (local non-Git) | OUTSTANDING |
| 9 | **Backup and recovery** | ROM download mode entry verified (BOOT + RESET); read-only `flash_id`; `read_flash` backup of both boards to a local non-Git folder. Never `erase_flash`, never eFuse writes. | `backup` (`S2a`) | `identify` (`S1`) complete (Items #1–#3); Item #16 `backup` scope approved | Hardware & Bench Verification Reviewer | ESP32-S3 (Node A), ESP32 (Node B if Option A), `esptool read_flash` | Full-capacity binary backups + SHA-256 hashes stored outside Git | OUTSTANDING |
| 10 | **Proposed commands (DO NOT RUN WITHOUT APPROVAL)** | See below. Exact `write` command lines populated only after Items #1, #7, #8, #9 are confirmed. | `write` (`S2b`) & `bench-observe` (`S2c`) | Items #1–#9 complete; Item #16 explicit `write` / `bench-observe` approval | Firmware & Build Reviewer & Project Owner | `flash-bench.ps1`, `ovl` CLI (`acquire-can`, `inspect`) | Signed/recorded command transcript with exact commit & port bindings (local non-Git) | DRAFT |
| 11 | **Expected idle boot** | After flashing Node A: zero unsolicited `OVL-WIRE-1` frames on its native USB port; boot/heap/stack logs on UART0 only; capture state Idle until an explicit start. | `bench-observe` (`S2c`, Node A alone first) | `write` (`S2b`) complete for Node A; Node B disconnected; UART0 + native USB monitored | Host Software & Evidence Reviewer | Node A + Node A CAN Pal (isolated), dual USB-C cables (`COM5`/`COM6` or observed ports), `ovl` CLI | Idle-boot UART0 log + native USB silence check showing `Idle` state (local non-Git) | OUTSTANDING |
| 12 | **Independent observation of no-TX** | Node A must not drive the bus: scope or logic analyzer on Node A TXD and on CANH/CANL showing no ACK, error or data frames from Node A. Software counters alone do not satisfy this. *(See Item 12 Observer Topology section below.)* | `bench-observe` (`S2c`/`S3`) | Items #4, #5, #6, #11 complete; calibrated/checked instrument attached with GND clip on GND only | Independent Hardware / Bench Reviewer | Logic analyzer (min: Node A `TXD` + `RXD` @ 500 kbit/s) or 2+ ch Oscilloscope (preferred: `CANH`, `CANL`, Node A `TXD`) | Timestamped logic/scope capture covering boot, idle, active Node B TX, reset, and rail transitions (local non-Git) | OUTSTANDING (needs instrument) |
| 13 | **Pass/stop criteria** | Pass: capture Complete, `rx_missed == 0`, `dropped_ring_frames == 0`, frame count consistent with the generator, item 12 shows silence. Stop: any ACK/TX seen, non-idle emission, flash-size mismatch, faulted or incomplete capture. *(See Thresholds & Stop Rules section below.)* | `bench-observe` (`S2c`/`S3`) | Items #11 and #12 active; bounded observation interval `[T_start, T_end]` defined | Safety & Hardware Verification Reviewer | Node A + Node B/reference + Item 12 observer + `ovl inspect --require-complete` | Reconciled pass/stop evaluation sheet + SQLite canonical digest (local non-Git) | DRAFT |
| 14 | **Disconnect test** | Deliberate USB unplug mid-capture on the bench: SQLite session keeps the prefix and records an unknown tail; host port closes without a leaked handle. | `bench-observe` (`S2c`/`S3`) | Item #13 nominal capture pass complete; controlled mid-capture USB unplug | Host Software & Evidence Reviewer | Node A + Node B/reference + Windows host `ovl acquire-can` / `inspect` | SQLite session with preserved prefix + explicit unknown tail + clean host handle close log (local non-Git) | OUTSTANDING |
| 15 | **Evidence handling** | Photos, readings, logs and captures kept locally outside Git; no VIN, plates or private paths in anything committed. Bench evidence labelled bench, never "vehicle". | `identify` -> `backup` -> `write` -> `bench-observe` (`S0`–`S3`) | Local non-Git evidence directory established before `S1` | Host Software & Evidence Reviewer | Encrypted/local non-Git evidence folder | Complete non-Git evidence manifest + repo privacy check (zero private data in Git) | OUTSTANDING |
| 16 | **Owner sign-off** | Name/date of explicit authorization to flash and power the bench, per item/stage (`identify`, `backup`, `write`, `bench-observe`). | `identify` -> `backup` -> `write` -> `bench-observe` (`S1`–`S2c`) | Independent reviewer sign-offs complete for the target stage; unexpired (< 24 h) owner approval JSON | Project Owner | Owner-held approval record (schema 1 JSON outside Git) | Dated, scoped, expiring owner authorization record (held outside Git) | NOT GIVEN |

## Proposed commands (read-only first; run only after item 16)

Identify and back up (per board, port as observed):

```powershell
python -m esptool --chip esp32s3 -p <NODE_A_PORT> flash_id
python -m esptool --chip esp32s3 -p <NODE_A_PORT> read_flash 0x0 <backup_size> <local_non_git_backup_A.bin>
```

Flash commands are deliberately not pre-filled: they depend on items 1, 7 and 8 and must be written once the artifacts and flash size are confirmed (no full-chip erase).

Bench capture (from the G1 guide):

```powershell
ovl acquire-can --port <NODE_A_PORT> --bitrate 500000 --bus-id 1 --duration 5 --workspace <local_non_git_workspace> --session bench-can-01
ovl inspect --workspace <local_non_git_workspace> --session bench-can-01 --require-complete
```

## Known caveats to resolve before approval

- The G1 guide states both boards "already enumerate and flash cleanly"; OVL-006H-B records that nothing has been flashed. Treat the guide's statement as unverified.
- Host serial assumptions (disposal, stale-input detection, close unblocking a pending read, USB fragmentation) are listed in OVL-006H-B as needing physical verification; they have not been.
- A permanently tied-high TXD/S board cannot send OBD requests; read-only OBD (G3) is a separate gate with a different device.
- Passing this checkpoint would pass at most `G1` for the bench configuration. It says nothing about vehicle safety, and the bench terminators and non-isolated wiring are unfit for any vehicle.

---

## Single-CAN-Pal inventory constraint & alternate Node B topology (SB12)

The owner currently holds **dual ESP32 boards** (one ESP32-S3 N16R8 + one plain ESP32) but **only one Adafruit CAN Pal (TJA1051T/3) breakout**. A lone silent listener cannot generate or validate bus traffic. Before leaving `G0`, the owner must select one of the following topologies and execute an **explicit checkpoint revision** to Items #2, #5, #6, #7, and #8:

| Topology Option | Node A (Listener) | Node B / Traffic Source | Bus Termination | Checkpoint Revision Required |
|---|---|---|---|---|
| **Option A — Second 3.3 V CAN transceiver on Node B** | ESP32-S3 N16R8 + Adafruit CAN Pal rev A (`TX->3V3`, `SLNT->3V3`, `RX->GPIO4`, `SW2=ON`) | Plain `esp32` (`esp32_bench_can_generator`, `TWAI_MODE_NO_ACK`, 500 kbit/s) + **reviewed second 3.3 V CAN transceiver** (`SLNT->GND`, `TX->GPIO5`, `RX->GPIO4`) | Node A `SW2=ON` (`120 Ω`) + Node B `120 Ω` = **`58–63 Ω`** measured unpowered | Revise Item #5 with exact second transceiver part number, pinout, and wiring photos |
| **Option B — Commercial USB-CAN traffic source instrument** | ESP32-S3 N16R8 + Adafruit CAN Pal rev A (`TX->3V3`, `SLNT->3V3`, `RX->GPIO4`, `SW2=ON`) | **Independently sourced, reviewed commercial USB-CAN instrument** capable of a controlled unacknowledged (`NO_ACK` / single-shot / bench-terminated) 500 kbit/s Classical CAN stream | Node A `SW2=ON` (`120 Ω`) + instrument `120 Ω` = **`58–63 Ω`** measured unpowered | Revise Items #2, #5, #6, #7, #8 to retire plain-ESP32 generator steps and record commercial instrument identity/driver/log format |
| **No second transceiver & no commercial source** | Same silent listener | None | Single-ended `120 Ω` only | **`BLOCKED`** — remain at `G0`; do not power or flash for `bench-observe` |

## Item 12 independent TX-silence observer topology

Software counters (`rx_missed`, `dropped_ring_frames`) **never** prove physical TX silence. Item #12 requires an independent instrument observing Node A while Node B / reference transmits, across **idle, boot, reset, active TX, and rail transitions**:

1. **Minimum acceptable topology (Logic Analyzer):**
   - **Connections:** 3.3 V-safe digital channels on **Node A CAN Pal `TX` (`TXD` pin, tied to `3V3`)** and **Node A CAN Pal `RX` (`RXD` pin -> `GPIO4`)**, with common **`GND` reference**.
   - **Protocol decode:** Classical CAN at `500 kbit/s` on `RXD`.
   - **Pass condition:** `TXD` stays continuously high (`3.3 V` recessive) for the entire observation window with zero dominant pulses, zero ACK-slot dominance, and zero error frames attributable to Node A.
   - **Explicit limitation:** A logic analyzer observes `3.3 V` single-ended logic only; it **cannot** establish differential bus voltage levels (`CANH - CANL`) or unpowered bus loading.
2. **Preferred topology (2+ / 3-Channel Oscilloscope):**
   - **Connections:** Probe **`CANH`**, **`CANL`** (differential math `CANH - CANL`), and **Node A `TX` (`TXD` pin)**. Ground clips on **`GND` ONLY** — never clip probe ground to `CANH` or `CANL`.
   - **Pass condition:** Differential bus shows clean `~2 V` dominant / `0 V` recessive transitions driven solely by Node B / reference (no ACK superposition or double-drive), while Node A `TXD` remains continuously `3.3 V` recessive.

## Observation intervals, thresholds, attribution & stop rules (SB12)

### 1. Matching observation intervals & reference trace attribution
- **Common bounded window `[T_start, T_end]`:** Every `bench-observe` run defines a synchronized window (nominal `5 s` at `500 kbit/s` via `--duration 5`, preceded by an idle-boot pre-window and followed by a post-stop teardown window).
- **Synchronization:** Align Node A's `ovl acquire-can` SQLite session, Node B / commercial reference TX log, and Item #12 observer capture using a common trigger edge (first known start-of-test marker frame or Node B start/stop edge).
- **Reference trace attribution:** The reconciled trace must match **standard (11-bit) and extended (29-bit) CAN IDs, DLC, payload bytes, frame order, and total frame counts** between the reference source and Node A's SQLite session over `[T_start, T_end]`, while Item #12 independently proves Node A contributed zero dominant bits/ACKs.

### 2. Loss & timeout thresholds (SB10 synthetic baselines as offline reference only)
> **Pre-bench baseline disclaimer:** Metrics from `SB10` (`SB10_LOAD_REPORT.md`) were measured on an offline synthetic duplex pipe + `SqliteSessionStore` + WPF `PassiveCanMonitorController`. They establish **software pipeline ceilings only** and are **not** physical USB-Serial/JTAG or CAN bus proof.

| Metric | SB10 Offline Synthetic Baseline | G1 Bench Pass / Fault Threshold |
|---|---|---|
| **Nominal frame loss** | `0` dropped over `12,000` frames (`60 s @ 200 fps`) and `4,000` frames (`2 s @ 2,000 fps`) | **`rx_missed == 0`**, **`dropped_ring_frames == 0`**, `0` unexplained losses vs reference trace over `[T_start, T_end]` |
| **Session completeness (nominal)** | `CompletenessStatus.Complete`, `OperationalOutcome.StoppedNormally`, 1:1 SQLite reopen reconcile | `ovl inspect --require-complete` passes; canonical digest preserved on reopen |
| **Host stop latency** | `127.16–198.65 ms` (nominal), `< 912 ms` (slow sink); target `< 3,000 ms` | Host stop completes cleanly in **`< 3,000 ms`** with zero leaked COM handles |
| **Disconnect mid-capture (Item #14)** | Preserved committed prefix (`387–390 / 600` wire; `128 / 500` monitor) + explicit unknown tail in `61.79–106.94 ms` | Committed prefix preserved, **`CompletenessStatus != Complete`**, explicit unknown tail recorded, zero silent `Complete`, zero auto-rearm, zero leaked handles |
| **Overload / backpressure** | Bounded `64`-entry device ring + `16 KiB` pipe threshold; explicit drop count | Any `rx_missed > 0` or `dropped_ring_frames > 0` in a nominal run **fails** G1 pass (triggers stop & investigation) |
| **Node B TX timeout** | N/A (hardware generator) | Node B halts permanently after `50` consecutive TX failures (`TWAI_MODE_NO_ACK`), zero indefinite retry |

### 3. Mandatory stop rules
Immediately de-power both boards (unplug USB), quarantine local evidence, and **stop** on any of:
1. Any dominant bit, ACK slot, error frame, or data frame attributable to Node A on `TXD` or `CANH`/`CANL`.
2. Any unsolicited `OVL-WIRE-1` frame on Node A native USB during `Idle` boot (Item #11).
3. Any `flash_id`, flash-size, chip-type, or `SHA-256` mismatch against the manifest/approval record.
4. Power-off `CANH–CANL` resistance outside `58–63 Ω` (both terminators ON) or any short among `5V0`, `3V3`, `GND`, `CANH`, `CANL`.
5. `rx_missed > 0`, `dropped_ring_frames > 0`, or unexplained frame-count/byte mismatch during a nominal run.
6. Faulted/incomplete capture on a nominal run, or silent `Complete` / leaked host handle on an Item #14 disconnect run.
7. Any thermal anomaly, smell, loose header/jumper, or unstable USB power.

### 4. Non-Git local evidence custody
- Store **all** photos, multimeter logs, `flash_id` outputs, `read_flash` backups, schema-1 approval JSONs, Item #12 scope/logic captures, Node B reference logs, and SQLite sessions in a **local non-Git workspace** (never inside the repository).
- Label every artifact `BENCH-G1` (never `vehicle`).
- Never commit local host paths, personal emails, serial numbers, real captures, or real VINs.

### 5. Unsuccessful-run incident template (record in local non-Git workspace)

```text
INCIDENT_ID:        BENCH-G1-INC-____
UTC_TIMESTAMP:      YYYY-MM-DDTHH:MM:SSZ
STAGE:              [ identify | backup | write | bench-observe ]
STOP_RULE_TRIGGERED:[ #1..#7 or other ]
GIT_COMMIT_40HEX:   ________________________________________
MANIFEST_SHA256:    ________________________________________
NODE_A_FW_SHA256:   ________________________________________
NODE_B_SOURCE:      [ Option A (ESP32 + transceiver) | Option B (Commercial USB-CAN) ]
OBSERVED_SYMPTOM:   <exact error, counter, or waveform observation>
EXPECTED_BEHAVIOUR: <checkpoint item # and expected result>
ITEM12_OBSERVER_LOG:<filename outside Git + TXD/CANH-CANL summary>
SQLITE_DISPOSITION: <session id, completeness status, unknown tail, digest>
CONTAINMENT_ACTION: <boards de-powered, cables disconnected, evidence quarantined>
UNBLOCK_REQUIRED:   <exact prerequisite & reviewer sign-off needed before retry>
```

## Tabletop blocking checks (SB12)

Evaluating any of the following conditions yields **`BLOCKED`** immediately; Gate `G1` remains **UNPASSED** and prior `G0` status is preserved:

| Check ID | Tabletop Condition | Disposition | Exact Failed Prerequisite |
|---|---|---|---|
| **TB-G1-01** | **Missing independent observer** (no logic analyzer or oscilloscope attached/recorded for Item #12) | **`BLOCKED`** | Item #12 (`Independent observation of no-TX`) |
| **TB-G1-02** | **Wrong firmware SHA-256** (manifest mismatch, stale commit, or pre-flash re-hash mismatch) | **`BLOCKED`** | Items #7 & #8 (`Firmware artifacts` / `Flash configuration`) |
| **TB-G1-03** | **Interrupted USB** (unexpected disconnect during nominal run, or Item #14 disconnect that loses prefix, omits unknown tail, emits silent `Complete`, or leaks host handle) | **`BLOCKED`** | Items #13 & #14 (`Pass/stop criteria` / `Disconnect test`) |
| **TB-G1-04** | **Unverified Node B** (plain `esp32` chip unverified, missing second transceiver with only 1 CAN Pal, or unrevised Option B commercial source) | **`BLOCKED`** | Items #2 & #5 (`Node B identity` / `Transceiver and wiring (Node B)`) |

## Reviewer & owner sign-off ledger (strictly blank)

| Role | Scope | Name / Credentials | Date | Decision / Status |
|---|---|---|---|---|
| **Hardware & Bench Verification Reviewer** | Items #1, #2, #6, #9 (`identify` & `backup`) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Lead Automotive Electronics Reviewer** | Items #4, #5 (wiring, `TX->3V3`, `SLNT->3V3`, Option A/B topology) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Firmware & Build Reviewer** | Items #7, #8, #10 (`write` manifest, SHA-256, offsets) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Independent Hardware / Bench Reviewer** | Item #12 (logic analyzer / oscilloscope TX-silence proof) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Host Software & Evidence Reviewer** | Items #3, #11, #14, #15 (ports, idle boot, disconnect, non-Git custody) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Safety & Hardware Verification Reviewer** | Item #13 (`bench-observe` pass/stop reconciliation) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| **Project Owner** | Item #16 (per-stage expiring authorizations & any `G1` decision) | — | — | **`NOT GIVEN`** |
