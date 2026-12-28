# Car unit: pass check worksheet

- **Print this page and fill in the print.** Keep it private, outside Git. Do not write serial numbers, photos or names in the repository.
- It covers every row of [section 4.4 of the vehicle plan](../../agents/REAL_VEHICLE_PLAN.md). Design: [CAR_UNIT_HARDWARE_SPEC.md](CAR_UNIT_HARDWARE_SPEC.md).
- **A filled-in sheet permits nothing.** Gates G1 to G5 are unpassed. Powering, flashing or transmitting on the bench needs the owner's separate approval first.
- **Desk only. Never do these checks on a car.** One failed or skipped row means the unit does not pass.

Unit label: ____________  Option (A / B): ______  Firmware commit: ____________________  Date: ____________

Multimeter: ____________________  Oscilloscope / logic analyser: ____________________

## 1. Look at it (nothing connected)

| # | Check | Pass | Result | OK? |
|---|---|---|---|---|
| 1.1 | CAN Pal: `SW2`, `R10`, `R11`, `C1` | All four removed | | ☐ |
| 1.2 | OBD plug contacts | Only 5, 6 and 14 fitted | | ☐ |
| 1.3 | CAN cable, board to plug | 0.3 m or less | ______ m | ☐ |
| 1.4 | Surge protector | Marking `27E`, short ground wire | | ☐ |
| 1.5 | R4 (10 kΩ) | Soldered at the CAN Pal's SLNT pin | | ☐ |
| 1.6 | C1 and C2, measured before fitting | 0.198 to 0.242 µF; 1.98 to 2.42 µF | ______ / ______ µF | ☐ |
| 1.7 | Box, cable clamp, labels | Closed, held, marked "car unit" | | ☐ |

## 2. Resistance and connections (no power, no USB)

| # | Measure | Pass | Result | OK? |
|---|---|---|---|---|
| 2.1 | CANH to CANL | 10 kΩ or more | ______ kΩ | ☐ |
| 2.2 | OBD 6 to CANH / OBD 14 to CANL / OBD 5 to GND | Under 1 Ω each | ____ / ____ / ____ Ω | ☐ |
| 2.3 | OBD 6 to 14, 6 to 5, 14 to 5 | No short; 6 to 14 is 10 kΩ or more | ____ / ____ / ____ | ☐ |
| 2.4 | **OBD 16 to every wire and to GND** | Open circuit | | ☐ |
| 2.5 | **OBD 4** and each other pin (1, 2, 3, 7 to 13, 15) to GND and to 5, 6, 14 | Open circuit | | ☐ |
| 2.6 | CANH to GND, diode mode, both directions | `OL` / `OL` | ______ / ______ | ☐ |
| 2.7 | CANL to GND, diode mode, both directions | `OL` / `OL` | ______ / ______ | ☐ |
| 2.8 | SLNT to 3V3, ARM off (R4 is there) | About 10 kΩ | ______ kΩ | ☐ |
| 2.9 | SLNT to Q1 collector: ARM off / ARM on | Open / under 1 Ω | ______ / ______ | ☐ |

## 3. Isolation (option A only)

Isolator fitted. Every cable that will be used in the car is attached. Laptop **not** connected.

| # | Measure | Pass | Result | OK? |
|---|---|---|---|---|
| 3.1 | **USB plug ground (laptop side) to OBD pin 5** | Open circuit, over 10 MΩ | ______ | ☐ |
| 3.2 | USB plug metal shell to OBD pin 5 and to the box | Open circuit | ______ | ☐ |
| 3.3 | USB plug 5 V to OBD pins 5, 6 and 14 | Open circuit | ______ | ☐ |
| 3.4 | Maker's document: 2,500 Vrms or more for the **whole module** | Seen by the reviewer | | ☐ |

A multimeter shows only that there is no direct connection. It does not prove the voltage rating.

**Option B:** write "NOT ISOLATED" here: ____________________ `TB-G2-03` stays blocked.

## 4. ARM off means silent (bench bus, witness on CANH/CANL)

Needs an oscilloscope, logic analyser or third CAN device. The other bench board supplies traffic. **Pass: no transmission at all, not even an acknowledgement.** The unit's own report does not count as a witness.

| # | ARM off, and then | Dominant bits / acknowledgements seen | OK? |
|---|---|---|---|
| 4.1 | Power up | ______ / ______ | ☐ |
| 4.2 | Press reset, 10 times | ______ / ______ | ☐ |
| 4.3 | Pull and refit USB, 10 times | ______ / ______ | ☐ |
| 4.4 | Flash the firmware (separate approval needed) | ______ / ______ | ☐ |
| 4.5 | Forced crash, and the restart after it | ______ / ______ | ☐ |
| 4.6 | App asks for data | ______ / ______ | ☐ |
| 4.7 | CANH to CANL with power on, bus disconnected, ARM off | 10 kΩ or more: ______ kΩ | ☐ |

To see acknowledgements, the sending board must have no other receiver on the bus. If its message is acknowledged, this unit did it.

## 5. Cut-off circuit (oscilloscope on `GPIO6` and SLNT)

SLNT low is below 0.3 × 3V3, about 1.0 V. SLNT high is above 0.7 × 3V3, about 2.3 V.

| # | Check | Pass | Result | OK? |
|---|---|---|---|---|
| 5.1 | ARM on, no heartbeat: SLNT | High | ______ V | ☐ |
| 5.2 | Heartbeat starts → SLNT low | 20 ms or less | ______ ms | ☐ |
| 5.3 | 60 ms pause in a running heartbeat | SLNT stays low | ______ V max | ☐ |
| 5.4 | **Forced hang, `GPIO6` stuck low** → SLNT high. 10 times, longest | 150 ms or less | ______ ms | ☐ |
| 5.5 | **Forced hang, `GPIO6` stuck high** → SLNT high. 10 times, longest | 150 ms or less | ______ ms | ☐ |
| 5.6 | Last CAN bit from the unit after a forced hang | 150 ms or less | ______ ms | ☐ |
| 5.7 | One single edge on `GPIO6`, ARM on | SLNT stays high | ______ V min | ☐ |
| 5.8 | ARM on, heartbeat running, then ARM off | SLNT high at once | ______ ms | ☐ |
| 5.9 | **ARM on, USB pulled while asking** | Silent at once | ______ ms | ☐ |

## 6. One hour at the highest request rate (bench only)

Room: ______ °C   Start: ________   End: ________

| Part | After 15 min | After 60 min | Pass | OK? |
|---|---|---|---|---|
| ESP32-S3 module | ______ °C | ______ °C | Not uncomfortably warm to touch | ☐ |
| CAN Pal | ______ °C | ______ °C | Same | ☐ |
| Isolator and its DC/DC converter | ______ °C | ______ °C | Same | ☐ |
| Box, outside | ______ °C | ______ °C | Same | ☐ |
| Recording at the end | — | Complete? ______ | No unexplained loss | ☐ |

## 7. Failures and notes

____________________________________________________________________________

____________________________________________________________________________

## 8. Sign-off

Two different people. The reviewer must not be the person who built the unit. **Leave these rows blank in the repository.**

| Role | Name | Date | Signature | Decision |
|---|---|---|---|---|
| Owner | | | | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
| Independent electrical reviewer (`D-5`) | | | | `OUTSTANDING — HUMAN REVIEW REQUIRED` |
