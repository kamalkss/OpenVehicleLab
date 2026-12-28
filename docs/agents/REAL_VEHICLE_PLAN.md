# Real-vehicle plan: ESP32 + CAN Pal, live data and faults

- **Status:** Proposal, revision 6, 2026-12-18. It authorizes no purchase, flashing, transmission or vehicle connection.
- **Goal:** the app connects to a real car through our own ESP32-S3 and CAN Pal, shows live data, and reads fault codes.
- **Cars:** Lexus IS250 2011, Honda CR-V 2015, Honda Civic 2008 (UK).
- **Owner choices:** ESP32 and CAN Pal are the main route. **No Techstream.** No dealer tool is needed anywhere in this plan.
- **Code baseline:** `main` at `6a3be30`. Package IDs `CAR-xx` replace the earlier `RV-xx` IDs.
- **Signal detail:** [signal plan](VEHICLE_SIGNAL_PLAN.md) says what we read from each car and how we prove it.
- **Rules that apply:** [SAFETY.md](../SAFETY.md), [AGENTS.md](../../AGENTS.md). Gates G1 to G5 are all unpassed.

## Owner rule (2026-12-18): read, never write

> We do not write anything into an ECU or anywhere else on the car. We only care about reading faults and the situation.
> Claude or Codex may check the situation through MCP, but never write a thing on the car.

- **Allowed:** the fixed read requests (current values, freeze frame, stored, pending and permanent codes) and the "continue" message a long reply needs. Asking does send frames on the car's network; it changes no stored data.
- **Never:** clearing codes, coding, programming, actuator tests, security access, or any free-form frame.
- **D-1 and D-3 are yes.** ADR 0004 was accepted on 2026-12-19, and every gate is still unpassed.
- **AI access:** the [read-only MCP server](../../src/OpenVehicleLab.Mcp/README.md) reads finished recordings only. It has no route to the car or to a port.

## 0. Where we are, and the next batch

**The software path is written and passes on the PC. It has never run on a board, and no unit is cleared for a car.**

### 0.1 Finished in software

| Package | Result |
|---|---|
| CAR-01 | Cause found and fixed: the test raced the start command. A second cause, a cancelled recorder reported as a cleanup failure, is fixed too |
| CAR-02, CAR-03 | Already merged. The read table now has 95 requests |
| CAR-04 | **Design changed, see 0.2** |
| CAR-05, CAR-06 | [Car reader engine](../../firmware/app/car_reader) and [ESP32 target](../../firmware/esp32s3_vehicle_reader/README.md). Listen-only unless built otherwise |
| CAR-07 | App reads both modules, keeps going when one is silent, and stops on any reader fault. One failure ends the connection; recovery is manual |
| CAR-08 | Separate `BenchPretendCar` and `G3CarRead` permissions. **There is no permission for listening to a car (G2) yet** |
| CAR-09 | Values the car reports as supported, limited to the read table. Slow values are asked less often |
| CAR-11 | "Live car" view in the `OvlCar` build, using the existing live and fault screens. No separate Coverage screen |
| CAR-12 | [Pretend car](../../firmware/esp32s3_pretend_car/README.md) for the second board. No error injection on the board yet; the PC version has it |

### 0.2 One design change to confirm

Revision 3 planned new messages in our own wire protocol. Instead, the car reader speaks a small part of the text language that ELM327 adapters use.
The app already had a tested path for that, from connection to recording, decoding and fault screens, so the car now uses the same path as the simulator.
The safety rule is the same: the request list is compiled into the firmware, and the app and firmware must hold the same version.
The cost is that raw car broadcasts are not recorded in the same session. CAR-10 would add that.

### 0.3 Next batch: the desk bench

| Order | Work | Who | Done when |
|---|---|---|---|
| 1 | Decision D-5 (D-1 and D-3 are answered above) and the ADR 0004 update | You | Written down and accepted |
| 2 | Order the parts in 4.5 | You | Parts on the desk |
| 3 | Permission scope and recorded listen-only session for a car (G2) | Software | Wrong permission refused before the port opens |
| 4 | Error injection on the pretend-car board | Software | Every fault in test 7 can be selected |
| 5 | Design review of the cut-off circuit and isolation | Your reviewer | Signed |
| 6 | Permission to flash the two bench boards | You | Time-limited approval for each board |
| 7 | Bench with the default, listen-only build | Together | Board connects over USB; app says it is built to listen only |
| 8 | Bench with the transmit build and the pretend car | Together | Tests in 7.1 pass |
| 9 | CAR-00 checklists | You | Section 3.3 complete for the IS250 first |
| 10 | Decision packets for G1, G2 and G3 | Together | Signed. Only then the first car session |

**Rows 6 to 8:** follow the [desk bench checklist](../hardware/DESK_BENCH_CHECKLIST.md).

**Software for rows 1, 3 and 4:** see the [next batch plan](CAR_NEXT_BATCH_PLAN.md) (CAR-35 to CAR-38, then CAR-27). CAR-25 and CAR-26 are built.

### 0.4 How to start the app for this

```powershell
dotnet run --project src/OpenVehicleLab.Desktop -p:OvlCar=true
```

Choose **Live car** on the Monitor tab. Without a valid permission file it refuses, and shows the build id that the permission must name.

## 1. Does this plan get us connected to a car?

**Yes for the IS250 and CR-V, and probably for the 2008 Civic.** Published logger guides list CAN at the diagnostic socket for all three model ranges, but your own cars are still unchecked. Each condition for connecting has an owner, a work package and a proof:

| # | Needed before connecting | Today | Delivered by | Proof |
|---|---|---|---|---|
| 1 | Electrically safe car unit | Bare CAN Pal: not allowed on a car | CAR-13 | Measurements in 4.4 |
| 2 | Firmware that can ask questions, but only approved ones | Written and compiled; never run on a board | CAR-05, CAR-06 | Bench tests 1 to 12 |
| 3 | App that can ask, receive and decode | Works against the PC pretend car | CAR-04, CAR-07, CAR-09 | Same data on bench and screen |
| 4 | Real data labelled as real | Done | CAR-02 | Saved session shows real origin |
| 5 | Permission for a car session | Done for reading; missing for listening only | CAR-08 | Wrong permission never opens the port |
| 6 | Screens for live data and faults | Done; tested on the PC only | CAR-11 | Full run against the pretend car |
| 7 | A pretend car to test on | Written and compiled; never run on a board | CAR-12 | All bench tests pass |
| 8 | Car facts confirmed | Unconfirmed | CAR-00 | Checklist in 3.3 |
| 9 | Independent check of our values | None | Basic handheld code reader | Comparison in section 8 |
| 10 | Review and your signature | Not given | CAR-15 | Signed decision packet |

**The app is ready for the car when all ten rows are done.** Nothing after row 10 is needed for standard live data and engine faults.

### 1.1 Check against the project's own blocking rules

The repository lists conditions that block any car connection. This plan answers each one:

| Rule | Blocks because | Cleared by |
|---|---|---|
| G1 | Bench safety not proven or signed | CAR-14, CAR-15 |
| TB-G2-01, TB-G3-01 | Car wiring, protocol and speed not confirmed | CAR-00 |
| TB-G2-02 | Termination switch on the CAN Pal | CAR-13: removed and measured |
| TB-G2-03 | No isolation | CAR-13: USB isolator, reviewer must accept (D-2) |
| TB-G2-04, TB-G3-06 | Silence and cut-off not proven | Checks in 4.4, bench tests 1 and 9 |
| TB-G2-05 | No surge protection, 12 V exposure | CAR-13: surge protector, no 12 V wire |
| TB-G2-06 | CAN type and speed unknown | CAR-00 |
| TB-G3-02 | Timing and traffic limits undocumented | CAR-03, CAR-14, CAR-15 |
| TB-G3-03 | Module or device identity unknown | CAR-03, CAR-08 |
| TB-G3-04 | Unsafe requests, or any "continue" message | CAR-03 blocks unsafe requests. **"Continue" messages need your decision D-3 and a rule change** |
| TB-G3-05 | No independent commercial reference | Handheld reader (D-4) |
| G2-PRE-03 | No electrical sign-off | D-5 and CAR-15 |
| G2-PRE-05 | No independent reference for listening tests | Bench witness in 4.5. On the car, a handheld reader cannot verify raw broadcasts, so the G2 packet must state this limit and the reviewer must accept it |

**Two of these I cannot do for you:** the electrical review and your own approval.

## 2. What we can get with this hardware

| Level | What you get | IS250 2011 | CR-V 2015 | Civic 2008 UK |
|---|---|---|---|---|
| **A. Standard live data** | RPM, speed, temperatures, airflow, throttle, fuel trims, timing, oxygen sensors, voltage, if the car supports them | Expected | Expected | Likely |
| **B. Standard faults** | Stored, pending and permanent engine codes, warning-lamp state, readiness, freeze frame | Expected | Expected | Likely |
| **C. Test results, calibration IDs** | Monitor results, software IDs | If supported | If supported | If supported |
| **D. Brand data** | Extra engine, gearbox, ABS and body values | Limited: see 6.1 | Good chance: module addresses are public | Unknown |
| **E. Broadcast traffic** | Fast values such as wheel speeds, steering and gear | Reported at the socket | Reported at the socket; public definitions exist | Reported at the socket, fewer signals |
| **Not possible** | Sensors no module reports; modules on K-line only; locked modules | - | - | - |

**Why the ESP32 is a strong choice**

- It can listen to broadcasts and ask questions in the same session.
- It supports 11-bit and 29-bit CAN IDs, so one unit suits Toyota/Lexus and Honda.
- We control gateway addressing and timing ourselves, instead of relying on an adapter's firmware.
- Approved requests are built into the firmware, so even a fault in the PC app cannot send anything else.
- The USB link, wire protocol, permission system and recorder already work with it on the bench.

**Its limits**

- It cannot talk K-line.
- We must prove the electrical safety ourselves. A commercial adapter would have done that for us.
- Without a dealer tool, some brand values will stay marked "unconfirmed".

### Never included

Clearing codes, coding, programming, actuator tests, security access, immobiliser work, and free-form commands. The firmware will have no function that can send them. "No codes found" is never shown as "the car is healthy".

## 3. Car facts

### 3.1 What is known

| Topic | IS250 2011 | CR-V 2015 | Civic 2008 UK |
|---|---|---|---|
| Protocol | Expected CAN, 500 kbit/s | Expected CAN, 500 kbit/s | **CAN reported,** 500 kbit/s, for the 2005-2011 range. K-line is also present on US cars. Blocked in the app until your car is checked |
| ID size | 11-bit expected | 29-bit | 29-bit if CAN, not confirmed |
| Standard request to all modules | `7DF` | `18DB33F1` (standard format; not confirmed for this car) | Same as CR-V if CAN |
| Engine | `7E0` / `7E8` | `18DA10F1` / `18DAF110` | Same as CR-V if CAN |
| Other modules | `7E1` gearbox, `7B0` ABS, `7C0` meter: reported for **other** Toyotas. Gateway `750`/`758` reported | Table in 6.2 | Unknown |
| Socket pins | CAN on 6 and 14 (Racelogic, AiM) | CAN on 6 and 14 (Racelogic) | CAN on 6 and 14 (Racelogic, AiM); 7 for K-line |

The pin and speed sources cover each model range. None confirms your exact cars. The ID sizes and module addresses are still expectations.

### 3.2 Civic decision

1. Look into the Civic's diagnostic socket with a torch. Do not insert anything. Note whether pins 6, 14 and 7 have metal contacts.
2. Let the handheld code reader connect and note the protocol it reports.
3. **CAN reported:** the Civic uses the same route as the CR-V.
4. **K-line reported:** the CAN Pal cannot read it. CAR-22 would add a separate K-line circuit, which also needs the car's 12 V supply and its own safety review.
5. Some modules may be on K-line even if the engine uses CAN. The app then shows them as "not reachable with this hardware".

### 3.3 Checklist per car (CAR-00, kept outside Git)

- Exact model, engine, gearbox and market.
- Which socket pins are fitted.
- Protocol reported by the handheld reader.
- Wiring diagram page for the socket, from a legitimate workshop manual for that car.
- Battery condition, existing warning lamps and existing codes.

## 4. Hardware: the car unit

Detailed proposal, unbuilt and unreviewed: [design and parts](../hardware/car-unit/CAR_UNIT_HARDWARE_SPEC.md).

### 4.1 Use of your boards

| Board | Role | On a car? |
|---|---|---|
| ESP32 + CAN Pal currently used as **listener** | Becomes the **car unit** after the changes below | Only after G2 and G3 |
| ESP32 + CAN Pal currently used as **generator** | Pretend car on the bench | **Never** |

Label both boards clearly.

### 4.2 Wiring

```text
Laptop on battery
   |  USB
[USB isolator, full speed]        <- separates the laptop from the car
   |  USB
[ESP32-S3]
   |  GPIO4  <---------------- RX    [CAN Pal]
   |  GPIO5  ----------------> TX    (pull-up to 3V3)
   |  GPIO6 heartbeat -> [cut-off circuit] -> [ARM switch] -> SLNT (pull-up to 3V3)
   |  3V3, GND --------------- Vcc, GND
                                |
                      CANH / CANL / GND
                                |
                   [CAN surge protector, NUP2105L type]
                                |
                      short cable, 0.3 m or less
                                |
             OBD plug: pin 6 = CANH, pin 14 = CANL, pin 5 = signal ground
             pin 16 (12 V) and every other pin: removed or never wired
```

Pin choices are a proposal. Check them against the board's pinout before wiring.

### 4.3 Why each part is there

| Part | Reason |
|---|---|
| **USB isolator** | The CAN Pal shares its ground with the laptop. This separates the two. It must support full speed (12 Mbit/s) and supply enough current for the ESP32 |
| **Surge protector** | Adafruit lists no separate protection part on the board. The transceiver chip itself is rated to ±58 V on the CAN pins, which is helpful but not a substitute |
| **Termination removed** | A car already has its two 120 Ω resistors. A third can disturb the bus. A switch can be knocked on, so remove the switch and resistors |
| **SLNT pull-up** | **The chip pulls SLNT low by itself, so an unconnected SLNT means "able to transmit".** The pull-up makes silent the normal state |
| **ARM switch** | A physical switch you control. Off means the unit cannot transmit, whatever the software does |
| **Cut-off circuit** | Allows transmission only while the firmware sends a steady heartbeat. If the ESP32 hangs, resets or loses the PC, the unit falls silent. The heartbeat must come from the supervising code, not an automatic timer output |
| **No 12 V wire** | Removes the most dangerous conductor. USB powers everything |
| **Box and cable clamp** | No loose jumper wires or breadboard in a car |

The repository's G2 draft calls this "Option A". It allows it, but **prefers** a purpose-built isolated CAN chip instead. The draft puts the isolation between the ESP32 and the CAN Pal. I propose a USB isolator because it needs far less soldering. The reviewer must accept that change (D-2).

### 4.4 Pass checks before the unit goes near a car

Printable form: [pass check worksheet](../hardware/car-unit/PASS_CHECK_WORKSHEET.md).

| Check | Pass |
|---|---|
| Resistance CANH to CANL, unpowered and powered | 10 kΩ or more |
| Continuity from each OBD pin | Only pins 5, 6 and 14 connected |
| Laptop ground to OBD pin 5 | No connection |
| ARM off, then power up, reset, unplug, flash, crash | No transmission at all, not even acknowledgements |
| ARM on, firmware hung on purpose | Silent within the limit set in the review |
| ARM on, USB pulled | Silent at once |
| One hour at the highest request rate | No part uncomfortably warm |

### 4.5 Parts to get

- USB isolator module, full speed
- NUP2105L-type CAN surge protector on a small board
- OBD-II male plug with separate pins, and an OBD-II female socket for the bench
- Small switch, resistors, capacitors, diodes and a transistor for the cut-off circuit
- Multimeter, plastic box and cable clamp
- **Basic handheld OBD code reader** that shows live data and supports CAN and K-line
- Recommended: a third CAN Pal or a USB logic analyser as an independent bench witness

**The handheld reader replaces Techstream as our reference.** The project's G3 rules require an independent commercial reference, and this is the cheapest way to meet that rule. It covers levels A and B.

## 5. Software and firmware

### 5.1 Overview

```text
WPF app: Connect | Live | Faults | Coverage
   |  asks with a short text command from the approved list
Permission check + exclusive lease
   |  USB, small ELM-style text protocol
ESP32 car firmware
   |- approved-read table, compiled in
   |- second guard directly before the CAN driver
   |- ISO-TP: long replies, 11-bit, 29-bit (gateway: CAR-21)
   |- listens before it asks (recording broadcasts: CAR-10)
CAN Pal -> car
```

Every request and reply is recorded with its time. Decoding happens on the PC, so recordings can be decoded again later.

### 5.2 What exists and what is missing

| Working on the PC | Still missing |
|---|---|
| Reader engine, permissions, app view, recording and fault screens | Any run on a real board |
| Pretend car with damaged, late, refused and "wait" replies | The same faults on the pretend-car board |
| Standard values and stored, pending and permanent codes | Brand data, gateway addressing, raw broadcasts |
| 30-minute limit per connection | A measured real-world update rate |

### 5.3 Car firmware

Target: `firmware/esp32s3_vehicle_reader`. The passive listener firmware stays unable to transmit.

1. Starts silent. The CAN driver starts in listen-only mode.
2. Listens first at the profile's one fixed speed. It never tries other speeds.
3. Changes to active only when the PC permission, the profile and the ARM switch all agree.
4. Sends each request **once**, with automatic retransmission disabled. If another frame wins the bus first, nothing was sent, so it tries again for up to 50 ms.
5. Allows one open request at a time, with a fixed minimum gap. Start at 10 requests per second.
6. Sends the "continue" message for long replies only to the module it just asked, and only up to a fixed size.
7. Handles "please wait" replies up to a fixed limit.
8. Goes silent on a bus error, missing acknowledgement, PC loss, full buffer or Stop. It never re-arms itself.

In active mode the ESP32 also acknowledges normal bus traffic, as every CAN device does. Only ARM off or listen-only mode is truly passive.

### 5.4 Approved requests

| Stage | Services |
|---|---|
| First active session | `01`, `02`, `03`, `07`, `0A` |
| Second step | `06`, and the calibration-ID part of `09` |
| Brand modules | `22` and `21` entries, each reviewed for one module |
| Blocked until D-6 | `3E 00`, `10 01`, `10 03` (diagnostic session) |
| **Never** | `04`, `08`, every other `10`, `11`, `14`, `27`, `28`, `2C`, `2E`, `2F`, `31`, `34` to `37`, `3B`, `3D`, `85` |

- One reviewed file generates the table for both the app and the firmware. The two must report the same version and checksum or the session will not start.
- The app sends the request's text. The firmware accepts it only if it matches a table entry exactly, and builds the frame itself.
- A test lists every possible request and fails if any is outside the table.
- The VIN is not in the table.

### 5.5 Speed

- Broadcast values arrive as fast as the car sends them.
- Requested values depend on how quickly the car answers. **The real rate is unknown until measured.**
- Start at 10 requests per second in total. Raise it in reviewed steps only if the bus stays error-free.
- Fast group: up to four chosen values. Slow group: temperatures and voltage every 5 to 15 seconds. Faults: at start and on request.
- Later: several standard values in one request, which should greatly improve the rate on CAN.
- Each value shows its age, and old values turn grey.

### 5.6 Screens

1. **Connect:** choose the car, check the device, permission and ARM state, listen, then go active.
2. **Live:** gauges, table and charts, with module, unit, age and state for each value.
3. **Faults:** grouped by module. Each module shows **checked**, **no reply**, **not supported**, **not reachable** or **not checked**.
4. **Coverage:** what was and was not read.
5. **Stop:** always visible. A red **CAR CONNECTED** banner shows on every tab.

Real sessions are named `car-`, stored in a folder outside Git, and never mixed with `sim-` or `bench-` sessions.

## 6. Brand data without dealer tools

Standard data works the same on all three cars. Brand data needs definitions, which we take from lawful public sources and confirm on the car.

| Level | Meaning | Shown as |
|---|---|---|
| 0 Reported | Public claim, perhaps for another car | Hidden, never sent |
| 1 Reviewed | Source, licence and exact read request checked | May be tried once, parked |
| 2 Observed | The car answered with the expected layout | "Unconfirmed" |
| 3 Cross-checked | Agrees with the dashboard, handheld reader or a known physical state | Normal value |

Without a dealer tool, some values will stay at level 2. The app will say so.

### 6.1 Toyota/Lexus

- Order: engine, gearbox, ABS, meter, then body modules through the `750` gateway.
- The [4piu toolkit](https://github.com/4piu/toyota-telemetry-tools) (MIT) documents `21` and `22` reads and gateway addressing as seen on a vehicle. Its signal names come from Techstream, so **we will not have that list**.
- The [Prado project](https://github.com/proatwork/toyota-1kd-ftv-obd2-pids) lists `21` blocks for a different engine. It states no licence, so treat it as a lead and copy nothing.
- Expect strong standard data and fewer brand values than on the CR-V.
- A module that only answers after a session change shows "needs a diagnostic session" (D-6).

### 6.2 Honda

`opendbc` (MIT) names these addresses for Honda modules. It reads a software version from them with one plain `22 F1 81` request and no session change:

| Module | Request address | In opendbc's CR-V 2015-16 data | In its European CR-V data |
|---|---|---|---|
| Engine | `18DA10F1` | Honda in general | Honda in general |
| Gearbox | `18DA1EF1` | No | **Yes** |
| Brakes and stability (VSA) | `18DA28F1` | **Yes** | **Yes** |
| Power steering | `18DA30F1` | No | No |
| Airbag | `18DA53F1` | **Yes** | No |
| Meter | `18DA60F1` | Honda in general | Honda in general |
| Gateway | `18DAEFF1` | No | No |

- "Yes" means opendbc holds replies from that module on at least one such car. Yours may differ.
- The airbag module comes last and needs its own decision.
- It also has broadcast definitions for this CR-V: RPM, speed, pedal, brake, gear and more. They were made for a different connection point. Racelogic reports similar signals at the diagnostic socket, but the message IDs still need checking there.
- None of this covers the 2008 Civic.
- Fault codes from modules other than the engine need a reviewed read request. I have not found a confirmed one for these cars.

### 6.3 The other repositories you named

- **taskmanager-j2534:** proprietary licence. Copy nothing, including its simulator.
- **openmvci:** built around other cables. It can clear codes. Reference only.
- **ESP32-C3 VIM:** forwards any CAN frame from Wi-Fi with no password. Do not use it on a car.

## 7. Work packages

S = one focused change. M = several files with tests. L = split before starting. Each package is one branch and one pull request.

### Phase 1: software, no hardware

| ID | Work | Size | Done when |
|---|---|---|---|
| CAR-01 | Fix the intermittent test that checks a cancelled start sends nothing | S | Cause written down; 100 full-project runs pass |
| CAR-02 | Real origin and session names for every source, including the wire path | M | No source can be saved without a stated origin |
| CAR-03 | Car profiles and approved-read table for the three cars, generated for C# and C++ | M | Same checksum in both; forbidden services fail the build |
| CAR-04 | New wire messages for request, reply, refusal and state | L | Shared C++ and C# test vectors; old recordings still open |
| CAR-05 | ISO-TP engine in portable C++: 11-bit, 29-bit, gateway, wait replies, limits | L | Runs on the PC with damaged, late and mixed replies |
| CAR-06 | Car firmware target with the rules in 5.3 | L | Builds; state tests pass; passive firmware unchanged |
| CAR-07 | App-side reader: one request at a time, per-module state, bounded recovery after a timeout | L | One silent module does not stop the others |
| CAR-08 | Separate permissions: bench-active, G2 car-listen, G3 car-read | M | Every wrong combination refused before the port opens |
| CAR-09 | Discovery per module, request scheduler, full standard value list, session limits | M | Every supported, decodable value can be shown |
| CAR-10 | Broadcast decoding from reviewed definitions. Built in software; checksums are still open, see [section 4.3a](VEHICLE_SIGNAL_PLAN.md) | M | Wrong ID size, length or checksum gives no value |
| CAR-11 | Connect, Live, Faults and Coverage screens; shared serial project | L | Full flow works against a software pretend car |

### Phase 2: bench

| ID | Work | Size | Done when |
|---|---|---|---|
| CAR-12 | Pretend-car firmware: Lexus-like and Honda-like modes, several modules, faults, error injection. It logs every frame it sees | L | Replies match an independent test list |
| CAR-13 | Build the car unit (section 4) | M | All checks in 4.4 pass |
| CAR-14 | Bench qualification (7.1) | M | All tests pass, evidence stored privately |
| CAR-15 | Decision packets for G1, G2 and G3; update to ADR 0004 | M | Reviewer and you have signed |

### Phase 3: cars

| ID | Work | Done when |
|---|---|---|
| CAR-00 | Car checklists in 3.3. **You can start this now** | Three checklists complete |
| CAR-16 | IS250, listening only (G2) | Clean recording, or a confirmed quiet socket |
| CAR-17 | IS250, live data and faults (G3) | Matches the handheld reader |
| CAR-18 | CR-V, the same two steps | Same |
| CAR-19 | Civic, if CAN is confirmed | Same |

### Phase 4: more data

| ID | Work |
|---|---|
| CAR-20 | Honda modules, one at a time |
| CAR-21 | Toyota/Lexus modules, one at a time |
| CAR-22 | Optional K-line circuit for the Civic |
| CAR-23 | Signal checking: candidate, single read, collect, review |
| CAR-24 | Fault descriptions and repair guidance with sources |
| CAR-25 to CAR-34 | More standard values, broadcast signals, calculated values and MCP tools: see the [signal plan](VEHICLE_SIGNAL_PLAN.md) |

**Order:** start with CAR-01, CAR-02 and CAR-03. Then CAR-04 and CAR-05, followed by CAR-06, CAR-07 and CAR-08. Then CAR-09 to CAR-11. CAR-12 can start once CAR-05 is ready. Order parts for CAR-13 early. **Phase 4 is not needed to connect to a car.** CAR-25 to CAR-31 need no hardware and can be built at any time.

### 7.1 Bench qualification

| # | Test | Pass |
|---|---|---|
| 1 | ARM off, all firmware states | Nothing transmitted |
| 2 | Every approved request, all three profiles | Exactly the listed frame, sent once |
| 3 | PC asks for an unknown entry number | Refused by the firmware |
| 4 | App and firmware tables differ | Session does not start |
| 5 | Known values, 11-bit and 29-bit | Exact match on screen |
| 6 | 0, 1, 2, 3 and 20 codes from two modules | Right codes, right module |
| 7 | No reply, refusal, wait, late and damaged replies | Right state; never zero, never "no faults" |
| 8 | Two modules behind `750` (needed for CAR-21 only) | Never mixed up |
| 9 | Pull USB, sleep the PC, kill the app, hang the ESP32 | Silent; saved data marked incomplete |
| 10 | Wrong bus speed | Detected while listening; nothing sent |
| 11 | Busy bus plus requests for one hour | No unexplained loss |
| 12 | 20 connect and stop cycles | 20 clean results |

The parts that software can show run on the PC: [bench test matrix](../hardware/car-unit/BENCH_TEST_MATRIX.md). That does not pass any of these tests on real boards.

A third CAN device or logic analyser should witness tests 1, 2 and 9. Otherwise the pretend car is the only witness.

## 8. First car sessions

**Every time:** parked outdoors, parking brake on, wheels chocked, in Park or neutral, healthy battery, nobody driving, cable clear of the pedals. Laptop on battery power with its charger unplugged. No other tool connected. Note the warning lamps before and after.

| Session | Ignition | ARM | What happens | Limit |
|---|---|---|---|---|
| 0 | On, engine off | - | Handheld reader only: protocol, codes, a few values. Unplug it | - |
| 1 | On, engine off | **Off** | Listen only | 60 s |
| 2 | On, engine off | On | One request: supported values | 2 min |
| 3 | On, engine off | On | Codes, readiness, freeze frame | 5 min |
| 4 | Idling | On | Six live values | 5 min |
| 5 | Idling | On | All supported standard values | 10 min |

- A quiet bus in session 1 is possible if a gateway blocks broadcasts. Session 2 then depends on the confirmed speed from 3.3, never on guessing.
- Review each session before the next.

**Stop and unplug at once if** a new warning lamp appears, the car behaves oddly, the app reports a bus error, or anything gets hot. Do not try again on the car. Go back to the bench.

**Proposed match limits:** identical codes; temperatures within 2 °C when steady; voltage within 0.2 V; 30-second average idle RPM within 3 %. The readings are taken at different times, so compare steady values only.

## 9. Main risks

| Risk | Control |
|---|---|
| Our unit disturbs the car's network | ARM switch, cut-off circuit, one request at a time, no retries, parked only |
| Ground fault between laptop and car | USB isolator, laptop on battery, no 12 V wire |
| Cheap isolator is weaker than claimed | Buy a module with a traceable chip; the reviewer decides |
| Wrong bus speed | One confirmed speed; listen first |
| Believable but wrong values | Levels in section 6; handheld reader |
| Civic turns out to be K-line, or has K-line-only modules | Now less likely for the engine; found early through CAR-00 |
| Real and simulated data mixed | CAR-02 comes first |
| VIN or private data leaks | VIN never requested; storage outside Git |

## 10. Decisions needed from you

| ID | Question | Recommendation |
|---|---|---|
| **D-1** | Make our own ESP32 unit the main G3 route? This changes proposed ADR 0004, which prefers a commercial adapter | Yes, as you asked. Keep every safety condition in that ADR |
| **D-2** | CAN Pal with a USB isolator, or a purpose-built isolated CAN board? | CAN Pal with the section 4 changes, **if the reviewer accepts it**. Otherwise change only the CAN board; all software stays the same |
| **D-3** | Allow our firmware to send "continue" messages for long replies? | Yes. Otherwise a module can report only two codes on CAN |
| **D-4** | Buy a basic handheld code reader as the reference? | Yes. The G3 rules need an independent reference |
| **D-5** | Who reviews the electrical design? | Someone with automotive electronics experience. I cannot sign this. **2026-12-19: nobody yet** |
| **D-6** | Allow diagnostic sessions for modules that refuse plain reads? | Not now. Decide per module after session 5 |
| **D-7** | Is the CR-V a UK car, and petrol or diesel? | Needed for its profile |

Decisions D-8 to D-10 are in the [signal plan](VEHICLE_SIGNAL_PLAN.md).

## 11. Milestones

1. **M1:** the app reads a software pretend car in Lexus and Honda modes (CAR-01 to CAR-11).
2. **M2:** the real car unit reads the pretend car and passes every bench test (CAR-12 to CAR-14).
3. **M3: ready to connect.** All ten rows in section 1 are done (CAR-00, CAR-15).
4. **M4:** live data and faults from the IS250 (CAR-16, CAR-17).
5. **M5:** the same from the CR-V, and the Civic if it has CAN.
6. **M6:** first non-engine module, probably the CR-V brake module.

## 12. Sources

Read directly:

- TJA1051 datasheet (SLNT default, silent mode, voltage limits): https://www.nxp.com/docs/en/data-sheet/TJA1051.pdf
- Adafruit CAN Pal guide: https://learn.adafruit.com/adafruit-can-pal/pinouts
- opendbc Honda addresses and requests: https://github.com/commaai/opendbc/tree/master/opendbc/car/honda
- Toyota addressing and reads: https://github.com/4piu/toyota-telemetry-tools/blob/main/docs/protocols.md
- Toyota addresses, different vehicle: https://github.com/proatwork/toyota-1kd-ftv-obd2-pids

From search summaries, to be checked before use:

- NUP2105L surge protector: https://www.onsemi.com/products/discrete-power-modules/esd-protection-diodes/nup2105
- Honda socket and years: https://pinoutguide.com/CarElectronics/honda_obd_2_pinout.shtml
- Toyota/Lexus socket: https://pinoutguide.com/CarElectronics/Toyota_lexus_obd2_diagnostic_pinout.shtml
- Protocols by make, with EU dates: https://krispygauge.com/docs/obd2/supported-vehicles

The cut-off circuit, USB isolator choice and pin assignments are my design proposals. They have not been built or tested.
