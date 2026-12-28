# Gate `G1` Bench Guide: ESP32 + Adafruit CAN Pal (TJA1051T/3), passive CAN bring-up

> **SAFETY GATE NOTICE (`docs/SAFETY.md`):** Gate `G1` covers an **isolated two-node desk bench, USB-powered, never connected to any vehicle**. The bench bus has termination switches **ON**, there is no galvanic isolation and no automotive TVS/ESD protection. **None of this is fit for a car.** Before any vehicle work (`Gate G2`) a separate design, protection and review is required, and the bench terminators must be removed.
>
> Gates `G1`–`G5` are **unpassed**. Nothing in this guide is a test result. Its checklists are proposals until the owner signs the checkpoint (`docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md`, item 16).

> **Update 2026-12-22:** the bench of 2026-12-18 used two ESP32-S3 boards and two CAN Pals. For the car reader, use the [desk bench checklist](DESK_BENCH_CHECKLIST.md).

---

## 1. Hardware you have

| Part | Role | Notes |
|---|---|---|
| ESP32-S3-WROOM-1 N16R8 dual USB-C board (CH343P bridge) | **Node A**, passive listener (`esp32s3_passive_can`) | 16 MB quad flash + 8 MB octal PSRAM. Left USB-C = native USB (`COM5`, data). Right USB-C = CH343P UART0 (`COM6`, logs only). GPIO35–37 are used by octal PSRAM and must never be used. The module marking is owner-stated and still to be confirmed by a read-only `flash_id` after sign-off. |
| ESP32 (plain `esp32` target) | **Node B**, bench generator (`esp32_bench_can_generator`) | No native USB. It is flashed through its own UART bridge port, which must be recorded separately. Its chip type is **not yet confirmed** (checkpoint item 2). |
| Adafruit CAN Pal (TJA1051T/3) × 2 | Transceivers for Node A and Node B | Vcc 3.3 V with an onboard charge pump, so no 5 V supply is needed. Screw terminal L / GND / H. Termination switch (two 60 Ω in series = 120 Ω). |

**Still needed before any electrical work:** an independent observation instrument (oscilloscope or logic analyzer, see §6). Software counters alone do not satisfy `G1`.

## 2. Solder first, power never

1. Solder a 7-pin header into each CAN Pal (the seven through-holes in the photo are bare).
2. Solder headers onto both ESP32 boards, or use firm jumpers. Loose wires cause intermittent bus errors and shorts.
3. Build the bench bus from a twisted pair of 10–30 cm, CANH to CANH, CANL to CANL, GND to GND, terminated at both ends by the two CAN Pal switches (**ON**).
4. **Multimeter, all power OFF, before any USB is plugged in:**
   - CANH to CANL reads **58–63 Ω** with both switches ON (about 120 Ω with only one ON; an open reads very high).
   - No short between 3V3, 5V0, GND, CANH and CANL.
   - Record the readings in the evidence pack (kept locally, not in Git).

## 3. Node A wiring (passive, must never transmit)

Firmware facts, verified in source: the TWAI driver is configured `TWAI_MODE_LISTEN_ONLY` with the TX pin set to `TWAI_IO_UNUSED`, RX on `GPIO4`. The receive task is pinned to Core 1 at priority 10.

| CAN Pal pin | Connect to | Why |
|---|---|---|
| **Vcc** | 3V3 | Logic and charge-pump supply. |
| **GND** | GND | Common ground. |
| **RX** (receive output from the transceiver) | **GPIO4** | Receive data into the ESP32. |
| **TX** (transmit data input to the transceiver) | **3V3** | Holds the transmitter recessive. **Never a GPIO.** |
| **SLNT** (silent mode) | **3V3** | Silent: transmitter off, receiver on. |
| CANH / CANL (terminal H / L) | the twisted pair | Bus. |
| Termination switch | **ON** | One end of the bench bus. |

> Labels are from the microcontroller's side: `TX` is the transceiver's TXD input, `RX` its RXD output. Confirm the silkscreen and pin 1 orientation before powering.

## 4. Node B wiring (generator, bench-only)

| CAN Pal pin | Connect to | Why |
|---|---|---|
| Vcc | 3V3 | Supply. |
| GND | GND | Common ground. |
| TX | **GPIO5** | Generator transmit (`kBenchTxGpio`). |
| RX | **GPIO4** | Generator receive (`kBenchRxGpio`). |
| SLNT | **GND** | Normal mode, so Node B can transmit. |
| CANH / CANL | the twisted pair | Bus. |
| Termination switch | **ON** | The other end of the bench bus. |

Node B runs `TWAI_MODE_NO_ACK` at 500 kbit/s, so it transmits without waiting for an ACK from Node A (which never ACKs). It halts for good after 50 consecutive transmit failures and does not re-arm (SAFETY.md: no indefinite retries). Its firmware carries a `BENCH-ONLY — NEVER CONNECT TO A VEHICLE` banner.

## 5. Power, boot and flash (blocked until checkpoint item 16 is GIVEN)

- Power each board from its own USB only. No external supply, no battery, no OBD pin 16 (+12 V) anywhere on the bench.
- Bring up **Node A first, alone** (Node B unplugged), then Node B, then both together.
- Flash only through the guarded tools:
  - `tools/hw-preflight.ps1`: read-only; opens no port; fails until the checkpoint is signed and the manifest hashes match.
  - `tools/flash-bench.ps1`: dry run by default; refuses `erase_flash`, eFuse burns and any unreviewed esptool subcommand; `write` needs item 16 GIVEN and verified SHA-256 hashes.
- Boot mode if the port does not appear: hold **BOOT**, tap **RST**, release **BOOT**.

## 6. Independent no-TX proof (required for `G1`)

Software counters cannot show that Node A is silent. An independent instrument must show, while Node B transmits, that **Node A drives nothing**:

- **Logic analyzer (minimum):** probe Node A's CAN Pal `TX` (must stay high for the whole run) and `RX` (decode CAN at 500 kbit/s; the ACK slot must stay recessive). Limit: it sees 3.3 V logic, not the differential bus levels.
- **Oscilloscope (preferred):** 2+ channels; CANH and CANL differential plus Node A's `TX`. Ground clips on **GND only**, never on CANH or CANL.

Pass only if Node A's TX stays at 3V3 and no ACK, error or data frame appears from Node A.

## 7. Tests (run in order; stop at the first unexplained result)

| Test | Action | Pass |
|---|---|---|
| T1 Node A idle | Node A alone, UART0 logs open, USB native port listened to | Boot logs on UART0 only; no frames on `COM5` until a start request. |
| T2 Bus idle | Bus connected, Node B unpowered | No frames, no errors; RX stays high. |
| T3 Generator on | Node B powered | Node B logs `BENCH-ONLY CAN GENERATOR active`; bus shows traffic on the scope. |
| T4 Capture | `ovl acquire-can --port <NODE_A_PORT> --bitrate 500000 --bus-id 1 --duration 5 --workspace <local> --session bench-can-01` then `ovl inspect ... --require-complete` | Complete session, frames recorded, no unknown loss. |
| T5 No-TX proof | Repeat T4 with the instrument on Node A `TX` and the bus (§6) | Node A TX constant high; ACK slot recessive; no error frames from Node A. |
| T6 Longer run | T4 with `--duration 60` | `rx_missed == 0` and `dropped_ring_frames == 0`; frame count consistent with the generator's rate. |
| T7 Unplug | Pull Node A's native USB mid-capture | Session keeps the prefix, records an unknown tail, no leaked port handle. |
| T8 Replay | `ovl replay` twice on the same session | Identical digests. |

Each result goes into the local evidence pack with the firmware hashes and instrument captures.

## 8. Female OBD-II pigtail (do not use in `G1`)

Keep any OBD-II connector disconnected from everything during `G1`. For future `G2` planning only: pin 6 = CANH, pin 14 = CANL, pins 4/5 = chassis/signal ground. **Pin 16 is unfused +12 V battery.** It must never reach an ESP32 or CAN Pal pin. Any vehicle connection needs `G2`: galvanic isolation, TVS/ESD protection, a hardware TX inhibit, and removal of all bench terminators (the vehicle already has its own).

## 9. Teardown and stop rules

- **Stop immediately** on smell, heat, unexpected frames from Node A, a flash-size mismatch, a faulted or incomplete capture, or any `ovl` failure. Unplug USB, label the board, and record the event.
- No automatic retry, re-arm or reconnect. Re-running any step needs a deliberate new decision.
- Bench evidence is labelled **bench**, never **vehicle**. Keep photos, logs and captures locally outside Git, with no VIN, plates or private paths.

## 10. Sources and status

- Firmware: `firmware/esp32s3_passive_can/main/app_main.cpp` (listen-only, `TWAI_IO_UNUSED`, RX GPIO4, Core 1 priority 10), `firmware/esp32_bench_can_generator/main/app_main.cpp` (NO_ACK, TX GPIO5, RX GPIO4).
- Safety: `docs/SAFETY.md`; checkpoint: `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md`; prior software checkpoint: `docs/tasks/OVL-006H-B.md`.
- Transceiver: Adafruit CAN Pal (TJA1051T/3). Pinout and silent-mode behaviour per the TJA1051 datasheet; charge-pump current limits are not verified here.
- **Not verified by this document:** the actual board silkscreen, the Node B chip, the CAN Pal SLNT default pull, bus voltage levels, and any electrical behaviour on hardware.
