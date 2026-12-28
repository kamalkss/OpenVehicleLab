# Car unit: hardware design

> **Design proposal — unbuilt and awaiting independent electrical review (`D-5`) and bench oscilloscope verification.**

- **Status:** offline engineering document (CAR-13). It permits nothing. Gates G1 to G5 are unpassed.
- Nothing here has been built, measured or connected. All timing figures are calculated.
- Measure the finished unit with the [pass check worksheet](PASS_CHECK_WORKSHEET.md). What the PC tests cover is in the [bench test matrix](BENCH_TEST_MATRIX.md).
- A later design draft for CAN FD with an isolated transceiver: [V2 isolated CAN FD](CAR_UNIT_V2_CANFD_ISOLATED_SPEC.md).
- Rules it must meet: [SAFETY.md](../../SAFETY.md), the [G2 design draft](../single-bus/G2_PROTECTED_DESIGN_DRAFT.md) and [section 4 of the vehicle plan](../../agents/REAL_VEHICLE_PLAN.md).

## 1. Choose an option

The car side is the same in both. Only the USB side differs.

| | **Option A: isolated (recommended)** | **Option B: battery only (owner-accepted risk)** |
|---|---|---|
| USB isolator | Yes, full speed 12 Mbit/s | **None** |
| Laptop | On battery is still the rule in the vehicle plan | **Battery only. The charger is physically unplugged** |
| `TB-G2-03` (isolation proof) | Meant to satisfy it, **pending** independent review (`D-5`) and acceptance of a USB isolator in place of an isolated CAN chip (`D-2`) | **Does NOT satisfy `TB-G2-03`** |
| Gate G2 | Can be put forward for review | **Stays blocked under the current rules.** Accepting the risk does not change the rule |

### 1.1 Option A: what the isolator must be

| Requirement | Why |
|---|---|
| `ADuM3160` (2,500 Vrms) or `ADuM4160` (5,000 Vrms), set to **full speed** | The ESP32-S3 USB port runs at 12 Mbit/s. A module strapped for low speed (1.5 Mbit/s) will not work |
| Isolated supply of 2 W, 400 mA or more at 5 V | The ESP32-S3 and CAN Pal run from the car side of the isolator |
| The **whole module** withstands 2,500 Vrms or more, with 4 mm or more between the two sides | `H-G2-01`. **Watch out:** many low-cost modules pair a good `ADuM` chip with a small DC/DC converter rated for only 1,000 to 1,500 V. The weakest part sets the rating |
| A document from the maker that states these figures | `TB-G2-03` needs evidence. The chip's name on a shop page is not evidence |

If no such module can be found, use an isolated CAN transceiver instead, such as `ISO1042` with an isolated 5 V supply. The G2 draft prefers that. The cut-off circuit must then be reviewed again, because `ISO1042` has no silent pin.

**Things that cancel the isolation.** Never connect any of these on the car side while the unit is on a car:

- the board's second USB socket (CH343P, UART);
- a programmer, a mains-powered oscilloscope or a grounded logic analyser;
- a metal box or cable shield that touches both sides.

### 1.2 Option B: remaining risks

Laptop ground and the car's signal ground are the same wire. The battery is the only separation.

| If this happens | Possible result |
|---|---|
| The charger is plugged in | Its earth or leakage current flows through the USB cable, the board and the ECU's signal-ground trace. The USB port, the board or **the car's ECU wiring** can be damaged |
| Any other cable joins the laptop to earth: monitor, wired network, printer, dock | Same as the charger |
| A fault puts battery voltage on the board | It reaches the laptop directly |

If the owner chooses this option: tape over the charger socket, use no other cable, and record the choice. It is not a substitute for `D-5`.

## 2. Wiring

```text
Laptop ==USB==[ isolator, option A only ]==USB== ESP32-S3 native USB socket

ESP32-S3                                   CAN Pal (termination parts removed)
  3V3  ------------------------------------ VCC
  GND  ------------------------------------ GND ------------+--- OBD pin 5
  GPIO4 <---------------------------------- RX              |
  GPIO5 ----------------------------------> TX   10k to 3V3 |
  GPIO6 --> [cut-off circuit] --> ARM pole 2 --> SLNT       |
                                     10k to 3V3 ---^        |
  GPIO7 --> ARM pole 1 --> GND                              |
                                                            |
                       CANH ---+------------------ OBD pin 6
                       CANL ---|--+--------------- OBD pin 14
                             [NUP2105L]--- pin 3, short -----+
```

- **OBD plug: pins 5, 6 and 14 only.** Pin 16 (12 V) and pin 4 (chassis ground) have no contact and no wire. Neither has any other pin.
- **CAN cable:** 0.3 m or less from the CAN Pal to the plug, CANH and CANL twisted. If you need reach, make the **USB** cable longer.
- **ARM switch:** two poles, moved together. Pole 1 tells the firmware (`GPIO7` low means armed). Pole 2 breaks the only path that can pull SLNT low. With the switch off, no software can make the unit transmit.
- Box and cable clamp. No breadboard, no loose jumper wires.
- Pins match `firmware/esp32s3_vehicle_reader`. Check the board's own pinout before wiring.

### 2.1 Remove the termination

Remove `SW2`, `R10`, `R11` and `C1` from the CAN Pal. A switch set to "off" is not enough (`TB-G2-02`). Afterwards CANH to CANL must read **10 kΩ or more**. The transceiver's own input resistance is 19 to 52 kΩ.

## 3. Surge protector: NUP2105L

SOT-23-3 package on a small adapter board, marking `27E`.

| Pin | Connect to |
|---|---|
| 1 | `CAN_H`, OBD pin 6 |
| 2 | `CAN_L`, OBD pin 14 |
| 3 | `GND`: OBD pin 5 and CAN Pal GND, by the shortest wire possible |

It sits **across** the lines, not in series, and as near the plug as the box allows. Datasheet: 24 V stand-off, 26.2 to 32 V breakdown at 1 mA.

**Checks with a multimeter, nothing powered, not on a car:**

| Measure | Expect | If not |
|---|---|---|
| CANH to CANL, resistance | 10 kΩ or more | Below about 200 Ω: termination still fitted, or a short |
| CANH to GND, diode mode, both probe directions | `OL` both ways | A reading of 0.5 to 0.7 V: wrong part, wrong pin or a damaged protector |
| CANL to GND, diode mode, both probe directions | `OL` both ways | Same |

Do the diode check on the protector's adapter board **before** joining it to the CAN Pal. A diode tester supplies only a few volts, so a good 24 V two-way protector shows `OL`. This does not prove that it will clamp a surge.

**For the reviewer:** the protector (about 30 pF per line), the transceiver and the cable together may exceed the 50 pF in `H-G2-05`. Measure it, or the reviewer must accept a figure.

## 4. Heartbeat cut-off circuit

**Purpose.** The CAN Pal can transmit only while SLNT is low. The transceiver pulls SLNT low by itself, so a 10 kΩ pull-up makes "silent" the normal state. This circuit pulls SLNT low only while `GPIO6` keeps toggling.

**Heartbeat.** The firmware toggles `GPIO6` once per loop, about every 1 ms, so a rising edge arrives every **T = 2 ms**. It does so only while transmitting is allowed. It sends 10 full cycles (20 ms) before it starts the CAN controller.

### 4.1 Circuit

```text
                          D1/D2 = BAT54S                      3V3
                                                               |
GPIO6 --[R1]--||--+---(A)--->|---(B)--+-------+            [R4]
              C1  |          D2       |       |               |
                  |                 [C2]    [R2]     ARM      +---- SLNT
                 _^_ D1               |       |     pole 2    |
                  |                   |       |  +---o/ o-----+
                 GND                 GND     GND |
                                                 | C
                              (B)--[R3]--------B|  Q1  BC847C
                                                 | E
                                                GND
```

| Step | What happens |
|---|---|
| `GPIO6` rises | C1 pushes charge through D2 into C2 |
| `GPIO6` falls | D1 resets C1 for the next push |
| C2 above about 0.8 V | Q1 conducts and SLNT goes low: released |
| `GPIO6` stops, **high or low** | A steady level cannot pass C1. C2 empties through R2 and R3, Q1 turns off, and R4 pulls SLNT high: silent |

### 4.2 Parts

| Ref | Part | Value and rating | Example part number |
|---|---|---|---|
| C1 | Polyester film capacitor | 0.22 µF ±10 %, 100 V | WIMA `MKS2D032201C00KSSD` ¹ |
| C2 | Polyester film capacitor | 2.2 µF ±10 %, 63 V | WIMA `MKS2C042201K00KSSD` ¹ |
| D1, D2 | Dual Schottky in series, SOT-23 | 30 V, 200 mA | Diodes Inc. `BAT54S-7-F`: pin 1 to GND, pin 3 to A, pin 2 to B |
| Q1 | NPN, SOT-23 | 45 V, 100 mA, gain group **C** | Nexperia `BC847C`: pin 1 base, pin 2 emitter, pin 3 collector |
| R1 | Resistor | 330 Ω ±1 %, 0.125 W | Yageo `RC0805FR-07330RL` |
| R2 | Resistor | 100 kΩ ±1 %, 0.125 W | Yageo `RC0805FR-07100KL` |
| R3 | Resistor | 22 kΩ ±1 %, 0.125 W | Yageo `RC0805FR-0722KL` |
| R4, R5 | Resistor. R4 is on SLNT; R5 is the same on CAN TX | 10 kΩ ±1 %, 0.125 W | Yageo `RC0805FR-0710KL` |
| S1 | ARM switch, two poles, two positions, latching | Rated for small signals (gold contacts) | Any that meets this. Check with a meter that both poles move together |
| U1 | Surge protector | See section 3 | onsemi `NUP2105LT1G` |
| U2 | USB isolator, option A only | See section 1.1 | Not chosen: needs the maker's evidence |

¹ Seen in distributor listings on 2026-12-22. Check every other number when ordering.

**Do not swap these:**

- **C1 and C2 must be film.** Ordinary X7R ceramic parts lose too much value with tolerance and temperature. The same calculation then gives a hold time of only 55 ms, which fails.
- **`1N5819` in place of `BAT54S`** has much higher reverse leakage, which shortens the hold time. Not covered by this calculation.
- **A MOSFET in place of Q1.** Its switching voltage varies too much between parts to fit the 60 to 150 ms window.

### 4.3 Timing equations

`k = C1 / (C1 + C2)`, `Rp = R2 ∥ R3`, `τ = C2 · Rp`

| # | Equation | Meaning |
|---|---|---|
| 1 | `V ← V + k · (VOH − 2·VF − V)` | C2 voltage after each rising edge |
| 2 | `V(t) = V∞ + (V0 − V∞) · e^(−t/τ)`, with `V∞ = VBE · R2/(R2+R3) − IL · Rp` | C2 voltage between edges, while Q1 conducts |
| 3 | `VON = VBE + R3 · (0.7·VIO/R4 + 10 µA) / hFE` | Needed for SLNT below 0.3·VIO: **released** |
| 4 | `VOFF = VBE + R3 · (0.3·VIO/R4) / hFE` | SLNT is above 0.7·VIO: **silent** |
| 5 | `t = τ · ln((V0 − V∞) / (Vx − V∞))` | Time to fall from V0 to Vx |

R1 · C1 = 73 µs, far below 1 ms, so each edge finishes in time.

**Worst case.** Every combination of these limits was calculated (256 cases):

| Quantity | Range used |
|---|---|
| C1, C2 | ±13 % (10 % tolerance, 3 % temperature) |
| R2, R3 | ±1 % |
| Diode drop VF | 0.10 to 0.24 V |
| VBE of Q1, 0 to 50 °C | 0.45 to 0.75 V |
| Gain hFE | 200 to 800 |
| 3V3 supply, taken as both VIO and VOH | 3.1 to 3.4 V |
| Leakage IL | 0 to 2 µA |

| Requirement | Limit | Typical | **Worst case** |
|---|---|---|---|
| Released after the heartbeat starts | ≤ 20 ms | 4 ms | **8 ms** |
| Stays released after the last rising edge. A 60 ms pause can leave 62 ms between rising edges | ≥ 62 ms | 103 ms | **64.7 ms** |
| Silent after the heartbeat stops | ≤ 150 ms | 105 ms | **143.0 ms** |
| One stray edge, for example at reset, does not release it | Below VOFF | 0.34 V below | **0.08 V below** |

**Check the two tight results by hand:**

*Hold.* C2 = 1.914 µF, R2 = 99 kΩ, R3 = 21.78 kΩ, VBE = 0.75 V, hFE = 200, VIO = 3.1 V, IL = 2 µA.
Rp = 17.85 kΩ, τ = 34.17 ms, V∞ = 0.579 V, V0 = 1.880 V, VON = 0.775 V.
t = 34.17 · ln(1.301 / 0.196) = **64.7 ms**.

*Silence.* C2 = 2.486 µF, R2 = 101 kΩ, R3 = 22.22 kΩ, VBE = 0.45 V, hFE = 800, VIO = 3.4 V, IL = 0.
Rp = 18.21 kΩ, τ = 45.28 ms, V∞ = 0.369 V, V0 = 2.346 V, VOFF = 0.453 V.
t = 45.28 · ln(1.977 / 0.084) = **143 ms**.

### 4.4 Limits of this design

- **Margins are small: 2.7 ms on the hold time, 7 ms on silence.** Measure C1 and C2 before fitting them, and measure the finished circuit with an oscilloscope.
- **The full 60 ms pause is covered only after 20 heartbeat cycles (40 ms).** Right after the 10 start-up cycles the worst case is 51 ms. A longer pause that early makes the unit silent, which is the safe direction. The request then fails.
- **A pause must be followed by a normal heartbeat.** Repeated 60 ms gaps would not keep it released.
- **More leakage shortens the hold time.** At 10 µA, for example on a hot or dirty board, it falls below 60 ms. Again the safe direction.
- A program that hangs while still toggling `GPIO6` is not caught. The heartbeat therefore comes from the main loop, never from a timer output.

### 4.5 What if one part fails?

| Fault | Result | Safe? |
|---|---|---|
| `GPIO6` stuck high or low, or its wire breaks | Silent within 150 ms | Yes |
| C1 open, D2 open, R3 open, Q1 open | Never released | Yes |
| D1 open | C1 is not reset, so the heartbeat stops pumping | Yes |
| C2 open | SLNT follows the heartbeat, about 1 ms on and off. Never steadily released; messages fail | Partly: can send damaged frames |
| **C1 short** | A steady high on `GPIO6` would release it | **No.** ARM switch still works |
| **R2 open** | C2 empties through R3 only: silence takes longer | **No.** ARM switch still works |
| **Q1 shorted, collector to emitter** | Released whenever ARM is on | **No.** ARM switch still works |
| **R4 open, or SLNT wire broken** | The transceiver pulls SLNT low by itself: **released even with ARM off** | **No. ARM does not help** |
| `GPIO5` (TX) stuck low | The transceiver stops driving after 0.3 to 5 ms | Yes |
| USB unplugged | The unit has no power and cannot drive the bus | Yes |

**The reviewer must decide** whether these single faults are acceptable. To reduce the worst one, solder R4 **directly at the CAN Pal's SLNT pin**, not at the switch, so that a broken wire leaves the pull-up connected. The worksheet tests R4 and Q1 before each use.

## 5. Questions for the independent reviewer (`D-5`)

1. Is a USB isolator acceptable in place of an isolated CAN chip (`D-2`)? Is the maker's evidence enough?
2. `H-G2-03` asks for a transmit path that is physically absent. This unit has one, held off by SLNT. Is it acceptable for listening sessions, or must the `GPIO5` wire be removed for them?
3. Are the single faults in section 4.5 acceptable?
4. Is a cut-off within 150 ms short enough?
5. Is the total capacitance on the CAN lines acceptable?

## 6. Sign-off (left blank on purpose)

| Role | Name | Date | Decision |
|---|---|---|---|
| Independent electrical reviewer (`D-5`) | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |
| Project owner: option A or B | — | — | **`OUTSTANDING — HUMAN REVIEW REQUIRED`** |

## 7. Sources

- NXP `TJA1051` data sheet, rev. 9: S pin levels, TXD time-out, bus input resistance.
- onsemi `NUP2105L` data sheet, rev. 13.
- Diodes Inc. `BAT54S` data sheet. Nexperia `BC847` series data sheet.
- Analog Devices [`ADuM4160` product page](https://www.analog.com/en/products/adum4160.html) and `ADuM3160`.
- Adafruit CAN Pal board files: SLNT goes only to the transceiver; termination is `SW2`, `R10`, `R11`, `C1`.
- Capacitors: [WIMA MKS 2](https://www.wima.de/en/our-product-range/metallized-capacitors/mks-2/), [2.2 µF listing](https://www.buerklin.com/en/p/wima/film-capacitors/mks2c042201k00kssd/42D328), [0.22 µF listing](https://uk.rs-online.com/web/p/film-capacitors/1082722).
