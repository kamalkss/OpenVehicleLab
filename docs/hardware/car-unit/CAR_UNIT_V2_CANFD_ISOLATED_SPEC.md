# Car unit V2: isolated CAN FD design

**Design Draft Only — No hardware built, tested, or flashed. Physical safety gates G1–G5 remain unpassed.**

- It permits nothing. Nothing here was built, measured or connected. No firmware for it exists.
- It does not replace the [V1 design](CAR_UNIT_HARDWARE_SPEC.md), which stays the design for a classic CAN car.
- Rules it must meet: [SAFETY.md](../../SAFETY.md) and the [G2 design draft](../single-bus/G2_PROTECTED_DESIGN_DRAFT.md).
- **What was read and what was not is listed in [section 10](#10-sources-and-what-was-not-read).** A figure marked *not read* must be checked before anyone orders a part.

## 1. Why a V2

| V1 limit | V2 answer |
|---|---|
| The ESP32-S3 CAN controller (TWAI) is classic only. Espressif: FD format frames "are not supported and will be interpreted as errors" | An external CAN FD controller, `MCP2518FD`, over SPI |
| Isolation rests on a USB isolator module whose DC/DC converter is often rated far below its signal chip (`D-2`) | The isolation moves to the CAN side: `ISO1042-Q1`, with an isolated supply **that must carry the same rating** |
| The only hold on transmitting is a transceiver pin and the circuit that drives it | Listen-only mode in the controller **and** a removable link in the transmit wire |

Espressif's driver documentation says a listen-only node transmits no dominant bits, including ACK and error frames. The ESP32-S3 errata summary read for this draft lists no TWAI item. A listen-only erratum is therefore **not** a confirmed reason for V2; FD support is.

## 2. Block diagram

```mermaid
flowchart LR
    XCVR[ISO1042-Q1<br/>isolation barrier]
    PC[Laptop on battery] <-- USB full speed --> MCU
    subgraph Host side
        MCU[ESP32-S3<br/>USB CDC, PSRAM ring buffer]
        CTRL[MCP2518FD<br/>CAN FD controller]
        MCU <-- SPI + INT --> CTRL
        CTRL -- TXD --> LINK{{TX link<br/>removed = passive}}
        PU[10 k pull-up to VCC1] --- TXD1
        LINK --> TXD1[ISO1042-Q1 TXD]
        TXD1 --- XCVR
        XCVR -- RXD --> CTRL
        PSU[Isolated 5 V supply]
    end
    subgraph Car side
        TVS[NUP2105L]
        OBD[OBD plug<br/>pins 5, 6, 14]
    end
    XCVR <-- CANH / CANL --> TVS
    TVS <-- stub 0.3 m or less --> OBD
    PSU -. VCC2, across the barrier .-> XCVR
```

Only two parts cross the barrier: the transceiver and the isolated supply. Nothing else may.

## 3. Parts

| Part | Role | Figures |
|---|---|---|
| `ESP32-S3` board with PSRAM | USB link, buffering | USB full speed, 12 Mbit/s (V1 design). PSRAM size depends on the board |
| `MCP2518FD` | CAN FD controller over SPI | 64-byte frames, data phase up to 5 Mbit/s or more, listen-only mode, microsecond time base counter. **All not read** |
| `ISO1042-Q1`, 16-pin `DW`, **reinforced** (not the `ISO1042B-Q1`, which is basic) | Isolated transceiver | 5,000 Vrms for 1 minute (UL 1577); ±70 V DC bus fault; ±30 V common mode; CAN FD to 5 Mbit/s; VCC1 1.71 to 5.5 V; VCC2 4.5 to 5.5 V; clearance and creepage over 8 mm |
| Isolated 5 V supply | Powers VCC2 | See section 4. **Not chosen** |
| `NUP2105L` | Surge protector | 24 V stand-off, 26.2 to 32 V breakdown at 1 mA, about 30 pF per line (V1 design) |

`ISO1042-Q1` transient figures on `CANH`/`CANL` to `GND2`, ISO 7637-2 pulses per the GIFT-ICT CAN EMC test: pulse 1 −100 V, pulse 2 +75 V, pulse 3a −150 V, pulse 3b +100 V. These are the chip's figures. They say nothing about the finished board.

**The transceiver has no silent or standby pin.** Its pins are the two supplies, the two grounds, `TXD`, `RXD`, `CANH` and `CANL`. The V1 cut-off circuit, which drives `SLNT`, cannot be reused.

## 4. Isolated supply for the car side

The barrier is only as strong as its weakest part. **Choosing `ISO1042-Q1` does not close `D-2` by itself**: the supply needs a maker's document stating a reinforced rating at least equal to what the reviewer requires.

| Option | Good | Against |
|---|---|---|
| A. Ready-made isolated DC/DC module, 5 V out | Simple; rating is on one data sheet | Cheap modules are often 1,000 to 1,500 V and functional insulation only. **Those fail** |
| B. Transformer driver, rated isolation transformer and regulator | The transformer can be chosen for the rating | More parts, board layout matters, needs review |
| C. A transceiver with built-in isolated power | One part across the barrier | Different part from the one above; **not read** |

Power from OBD pin 16 is **not** an option: V1 keeps pin 16 unconnected, and so does V2.

**Creepage and clearance.** Keep at least 8 mm, the transceiver's own figure, between every host-side and car-side conductor on the board: a clear band under both parts that cross, no copper pour or trace in it, and none on inner or bottom layers either. `H-G2-01` asks 8 mm for reinforced and 4 mm for basic. Check mounting holes, screws and the USB shell against the same band.

## 5. CAN lines

- `NUP2105L` across `CANH`, `CANL` and car-side ground (`GND2`, OBD pin 5), as near the plug as possible, with the shortest ground wire.
- Stub from the board to the plug: **0.3 m or less**, `CANH` and `CANL` twisted.
- **No termination**, no footprint and no switch for one (`H-G2-04`).
- `H-G2-05` allows 50 pF of added capacitance. The protector alone is about 30 pF per line, so the total with transceiver, board and stub **must be measured** and may fail. It matters more at 5 Mbit/s.

## 6. Passive listening and the transmit path

Listening sessions (`G1`, `G2`):

1. The **TX link** is removed. The controller's transmit pin then reaches nothing, and the 10 kΩ pull-up holds the transceiver's `TXD` high, which is recessive. No software can change this.
2. The controller is also put in listen-only mode. This is the second layer, not the first.
3. In this state the unit sends no ACK. Another node on the bus must acknowledge. On a bench that means two other nodes.

`H-G2-03` asks for a transmit path that is physically absent. Removing the link is meant to meet it; the reviewer decides. The link must be on the host side, visible, and checked with a meter before each session.

**Sending read requests (later gates only) is not designed here.** It needs a heartbeat cut-off that holds `TXD` high when the firmware stops, in the manner of V1 section 4. That circuit must be designed, calculated and reviewed. Until then the link stays out.

## 7. SPI and USB budget (calculated, not measured)

Assumed bus: 500 kbit/s arbitration, 5 Mbit/s data, the bus completely full.

| Frame | Time on the bus, about | Frames per second, about | SPI bytes per frame, about |
|---|---|---|---|
| 64 bytes | 180 µs | 5,500 | 90 (76-byte receive object with timestamp, plus commands) |
| 0 bytes | 66 µs | 15,000 | 24 |

| SPI clock | Share of time in transfer, 64-byte frames | 0-byte frames |
|---|---|---|
| 17 MHz | 23 % | 17 % |
| 10 MHz | 40 % | 29 % |

- The controller's highest SPI clock is **not read**. Interrupt, chip-select and driver time are not included and may be larger than the transfer.
- The controller's message memory is **not read**. If it is 2 KB, it holds about 26 full frames, under 5 ms of a full bus. The receive task must empty it sooner than that, from a high-priority interrupt into a PSRAM ring.
- USB: 5,500 frames of 64 bytes with about 20 bytes of framing is about 460 kB/s, or 3.7 Mbit/s. Whether the USB serial link sustains this must be measured.
- **Every loss is counted and recorded** as a gap, at the controller (overflow) and at the ring.
- A 32-bit microsecond counter wraps after about 71 minutes. Firmware extends it; host time is never used to order frames.

## 8. Single faults

| Fault | Result | Safe? |
|---|---|---|
| Firmware hangs or resets, TX link out | Nothing reaches `TXD` | Yes |
| Firmware hangs, TX link in | The controller keeps its last mode; a stuck low `TXD` is released by the transceiver's dominant time-out, but short faulty frames are possible | **Partly** |
| TX link left in by mistake | Passive then depends on listen-only mode alone | **No.** Meter check and marking are the only guard |
| Pull-up missing or open, link out | `TXD` depends on the transceiver's own default (**not read**) | **Unknown.** Test T15b |
| Controller fails with its transmit pin low, link out | No effect on the bus | Yes |
| Isolated supply fails | Transceiver car side unpowered, bus pins high-impedance (maker's claim) | Yes |
| Supply short across the barrier | Isolation lost; laptop ground meets car ground | **No.** Laptop on battery remains the rule |
| `NUP2105L` short | The bus is disturbed | **No.** Multimeter check before each use, as in V1 |
| Transceiver damaged, driving the bus | Bus disturbed; unplug | **No.** Unplug at once |

## 9. Bench qualification added to the V1 matrix

Tests T01 to T12 are in the [bench test matrix](BENCH_TEST_MATRIX.md). These are added for V2. None has been run.

| # | Test | Pass |
|---|---|---|
| T13 | 64-byte FD frames from a second node, at 500 kbit/s and 5 Mbit/s, one hour at full load | Every byte and timestamp order correct; every lost frame counted; no error frame or ACK from the unit |
| T14 | Bit rate switch: frames with and without it, a wrong data bit rate set on purpose | Right settings decode all; wrong settings stop with a clear error and still send nothing |
| T15a | Isolation high-voltage test of the assembled barrier, unpowered, at the voltage and time the reviewer sets for the chosen class | No breakdown; then 100 MΩ or more at 500 V DC |
| T15b | TX link out, power up, reset, brownout, and with the pull-up lifted | An oscilloscope on `CANH`/`CANL` shows no dominant bit from the unit |

A high-voltage test can damage parts and is dangerous. It is done by someone qualified, on a unit that is not connected to a car or a PC.

## 10. Sources, and what was not read

**Read on 2026-12-26:**

- TI `ISO1042-Q1` data sheet, `SLLSFA5B` (revised October 2020), pages 1 to 8: <https://www.ti.com/lit/ds/symlink/iso1042-q1.pdf>.
- Espressif ESP32-S3 TWAI driver page: <https://docs.espressif.com/projects/esp-idf/en/latest/esp32s3/api-reference/peripherals/twai.html>, and the errata summary index of the ESP32-S3.
- `NUP2105L` figures are taken from the V1 design, which cites its data sheet.

**Not read:**

- The `MCP2518FD` data sheet and errata: the maker's site and one copy elsewhere refused the request. Every figure for it here is unconfirmed.
- ISO 11898 timing limits, any isolated supply part, and the behaviour of `ISO1042-Q1` with `TXD` left open.

## 11. Open questions for the reviewer (`D-5`)

1. Is a removable link acceptable as the "physically absent" transmit path of `H-G2-03`?
2. Which isolation class is required, and which supply option meets it?
3. Can `H-G2-05`'s 50 pF be met with this protector, and is it still right for CAN FD?

| Role | Name | Date | Decision |
|---|---|---|---|
| Independent electrical reviewer (`D-5`) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| Project owner | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
