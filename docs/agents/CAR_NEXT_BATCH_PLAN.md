# Next batch: ready to listen to the car, and ready for the desk bench

- **Status:** Proposal, 2026-12-18. It authorizes no purchase, flashing, port access, transmission or vehicle connection.
- **Parents:** [real-vehicle plan](REAL_VEHICLE_PLAN.md), [signal plan](VEHICLE_SIGNAL_PLAN.md).
- **Starts from:** pull request 52 (CAR-25, CAR-26, MCP server), once merged.
- **Rule:** read, never write. Nothing in this batch adds a request to the read table.

## 1. Goal

When this batch is done, no missing software stands between us and the desk bench, or the first listening session on the IS250.
What remains is hardware, the electrical review and your approvals.

## 2. What the code shows today

| Finding | Where | Effect |
|---|---|---|
| The app has no way to listen to a car. The only related permission, `G2Reserved`, is always refused | [ClosedPolicyAcquisitionHost.cs](../../src/OpenVehicleLab.Adapters.Wire/ClosedPolicyAcquisitionHost.cs) | The first car session cannot happen |
| A listen-only recorder already works for the desk bench: passive firmware, recording, live frame list | [BenchLiveView.cs](../../src/OpenVehicleLab.Desktop/Bench/BenchLiveView.cs) | Reuse it. No new firmware is needed for the first listening session |
| The recorder is tested at 2,000 frames per second, for 2 seconds | [SB10 report](../hardware/single-bus/SB10_LOAD_REPORT.md) | A full bus is about 3,800. One minute at that rate is unproven |
| The frame viewer keeps 10,000 rows. Counts stay exact | [CanFrameProjectionOptions.cs](../../src/OpenVehicleLab.Core/Diagnostics/CanFrameProjectionOptions.cs) | At full rate, rows cover under 3 seconds |
| The pretend-car board always runs with no fault and 12 codes | [app_main.cpp](../../firmware/esp32s3_pretend_car/main/app_main.cpp) | Bench test 7 cannot be done on real boards |
| The car reader counts broadcasts and throws them away | [car_reader.cpp](../../firmware/app/car_reader/src/car_reader.cpp) | Recordings cannot be used later to find signals |
| ADR 0004 still prefers a commercial adapter and forbids "continue" messages | [ADR 0004](../adr/0004-active-single-transceiver-reader-limits.md) | It contradicts your decisions and cannot be accepted as written |

## 3. Work packages

Each is one branch and one pull request. S, M and L mean the same as in the main plan.

| Order | ID | Work | Size |
|---|---|---|---|
| 1 | **CAR-35** | Listen to a car: permission and screen | M |
| 2 | **CAR-36** | Prove recording at full bus rate | M |
| 3 | **CAR-37** | Choose faults on the pretend-car board | M |
| 4 | **CAR-38** | Bring ADR 0004 and the safety documents up to date | S |
| 5 | **CAR-27** | Record broadcasts and replies together | L |

CAR-35 to CAR-38 are independent of each other. CAR-27 uses the limit measured in CAR-36.
**If you want a smaller batch, stop after CAR-38.** CAR-27 is not needed to connect to a car.

### 3.1 CAR-35: listen to a car

**Choice:** use the existing passive firmware, not the car reader. It contains no transmit function at all, so it is the safest first contact.
With the SLNT pull-up from the main plan, it also never sends the heartbeat that would allow transmission.

| Change | Detail |
|---|---|
| Permission | New `G2CarListen` scope. `G2Reserved` stays refused. No scope implies another |
| Build | Only the `OvlCar` build can use it. The bench build refuses it |
| Screen | "Live car" gets a third purpose: **Real car, listen only** |
| Car | The chosen car is stored in the recording. The speed is fixed at 500 kbit/s and never searched |
| Time | Stops by itself after 60 seconds |
| Storage | `car-` session name, in the real-car folder outside Git |
| Display | Frame list, frame rate, errors and lost frames. No decoded values: no car signal is confirmed yet |
| Civic | Stays blocked until its socket is checked |

**Built in software on 2026-12-18.** Tested on the PC against software boards only; no port was opened and the screen has not been used with a real board.

A quiet bus shows **"No traffic seen. This does not show whether the car is healthy or which network it uses."**

**Done when:**

- Every wrong combination of scope, build, board and expired permission is refused before the port opens.
- Connecting a car reader board here by mistake, or a passive board in the reading view, gives a plain message.
- A simulated stream gives a saved session labelled real, with the car named. The invented bench gauges never appear for it.
- Unplugging mid-recording keeps what was received and marks it incomplete.

### 3.2 CAR-36: recording at full bus rate

Run the real decoding, recording and SQLite path against a software stream. The stream carries its own frame counter.

| Test | Frames | Pass |
|---|---|---|
| 3,800 per second for 60 s | 228,000 | No loss; every frame found again after reopening |
| 2,000 per second for 10 min | 1,200,000 | Same |
| Disk made slow on purpose | - | Loss is counted and shown, and the app stays responsive |
| Open the 228,000-frame recording | - | Counts are exact, and any part can be viewed |

- The viewer loads a chosen part of the recording, instead of only the first 10,000 rows.
- The storage limit is 256 MB per recording. By my estimate, full rate reaches it after roughly 5 minutes. Reaching it must stop cleanly and say why.
- If a target fails, we write down the highest rate that passed and the app shows it as the limit.
- **This proves the PC side only.** The ESP32 and USB rate is measured on the bench.

**Measured on 2026-12-18** on the development PC, Release build, against a software board with the firmware's
2,048-frame queue and 16 KiB USB buffer:

| Test | Result |
|---|---|
| 3,800 per second for 60 s | 228,000 of 228,000 saved and found again. Database 24 MiB. Slowest single commit 163 ms |
| 2,000 per second for 10 min | 1,200,000 of 1,200,000 saved and found again. Database 125 MiB. Slowest single commit 411 ms |
| Read the last rows of the 228,000-frame recording | 1.3 s |
| Slow disk, and reaching the storage limit | Covered by the existing tests: loss is counted; the limit stops with a reason |

No rate limit had to be added. The two long tests are `Explicit` and are not part of `verify-all.ps1`.
At 3,800 per second the queue holds about 0.5 s, so a disk stall longer than that would lose frames and be reported.
The frame view reads 10,000 rows at a time; Next, Previous and "Go to append index" read the other parts.
The screen itself was not clicked through, and app responsiveness during recording was not measured.

### 3.3 CAR-37: faults on the pretend-car board

| Change | Detail |
|---|---|
| Choose a fault | Press the board's BOOT button to step through the eight cases the PC version already has |
| Number of codes | Second setting: 0, 1, 2, 3 or 20 codes, as bench test 6 needs |
| See the choice | Printed on the board's log port, and repeated in a pretend broadcast frame |
| Traffic | Quiet, normal or busy, for bench test 11 |
| Start-up | Always begins with no fault |

**Done when** each choice gives the same replies as the PC version in a shared test, and the firmware compiles.
The BOOT button is on GPIO0 on most ESP32-S3 boards. Yours must be checked before flashing.

**Built on 2026-12-19, not flashed.** Hold the button under 1 s for the next fault, 1 to 3 s for the next number
of codes, 3 s or more for the next traffic level (see the [board README](../../firmware/esp32s3_pretend_car/README.md)).
The native tests show a car switched by button replies exactly like one built that way, for every fault and code count.
The firmware compiles with ESP-IDF 5.2.7 (11-bit profile; the 29-bit build was not made).

### 3.4 CAR-38: documents that match your decisions

Edit ADR 0004 but leave it **Proposed**. Only you can accept it.

| Topic | Now | Change to |
|---|---|---|
| Main route | Commercial adapter preferred | Our own ESP32 unit, as you decided (D-1). A handheld reader is the reference |
| Long replies | "Continue" messages forbidden | Allowed only to the module just asked, up to a fixed size (D-3) |
| Services | `01 02 03 07 0A` | Add `06` and `0904`. The VIN stays forbidden |
| Request list | Three example requests | Read table version 2 and its checksum |

Also: list all current permission scopes in [SAFETY.md](../SAFETY.md), and add the ADR to the decision queue. Reviewer and approval cells stay blank.

**Done on 2026-12-19.** ADR 0004 is revised and still Proposed. It lists one difference for you to decide: the car reader
does not refuse a request again after it timed out. `SAFETY.md` already listed every scope on this branch.

**Decided on 2026-12-19:** refuse the repeat (built as CAR-42, tested on the PC only) and accept ADR 0004.

### 3.5 CAR-27: broadcasts and replies together

| Topic | Plan |
|---|---|
| Firmware | The car reader can also print each received frame: counter, time, ID and data. Off unless the app asks |
| Clock | Replies get the same ESP32 time, so both can be compared |
| Loss | A gap in the counter is recorded as loss. It is never hidden |
| Switching to active | The CAN controller restarts and misses frames for a moment. This is marked as a known gap |
| Safety | No new request and no new way to send. Works with the transmitter off |
| Saving | Both kinds go into one session. Fault and frame screens each read their own kind |

**Done when:**

- In one pretend-car recording, a changing RPM reply and a broadcast carrying the same RPM line up in time.
- All existing reader tests still pass with broadcasts switched on.
- Slow or blocked USB never delays the fault checks or keeps the transmitter alive.

**Built in software on 2026-12-21**, not flashed. Results and limits are in
[section 4.3](VEHICLE_SIGNAL_PLAN.md). Two points differ from the table: there is no counter on each line, because the reader sends
running totals instead, and broadcasts start after the first answer, so the controller restart is normally not in the recording.
The reply is compared with the frame it arrived in; the pretend car has no broadcast that carries the same RPM.

This is the largest risk in the batch, because the text link has only carried short replies so far. If it cannot keep up, we lower the proven limit and consider the binary format later.

### 3.6 Added 2026-12-19: Bluetooth ELM327 adapter

The owner has a generic adapter labelled "OBD Advanced, Bluetooth Scan tool" (ELM327 type, going by its look).
Whether it is classic Bluetooth or BLE, its real chip version and what it supports are **not yet known**.
On 2026-12-19 the development laptop had no such device paired.
It is a second, quicker way to read a car. It does not replace the ESP32 unit, and its firmware is outside our control.

| Order | ID | Work | Size |
|---|---|---|---|
| 1 | **CAR-39** | Find the adapter and connect to it | M |
| 2 | **CAR-40** | Read the engine section through it | M |
| 3 | **CAR-41** | Scan other modules (ABS, airbag, transmission, body), one car at a time | L |

**CAR-39: find and connect**

- New "Bluetooth adapter" section with a **Search** button. It lists paired devices and nearby ones, and says which of the two each is.
- Pairing stays in Windows settings. The app opens that page and never stores a PIN.
- Classic Bluetooth is used through its Windows COM port and comes first. BLE is added only if the adapter turns out to need it.
- Searching opens no connection. Connecting needs its own permission scope, tied to the one device you chose, with an expiry.
- The device address is not written to Git, logs or recordings.

**Built in software on 2026-12-19:** search and the adapter check, tested against a pretend adapter. The search ran on the
development laptop. No adapter has been connected and the screen has not been clicked through.
It is a fourth choice under "Live car". Whether a Bluetooth COM port reports an arrival time, which the permission
check needs, is unconfirmed.

**CAR-40: engine section**

- Stored, pending and permanent codes, freeze frame, readiness, misfire and sensor test results, live values.
- Only requests already in the approved read table, plus a fixed list of adapter setup commands. No typed commands, no code clearing, no VIN.
- An adapter that drops a long reply or rejects a command is shown as **could not read**, never as no faults.
- Recorded like other sessions, labelled with the car and this adapter.

**CAR-41: other modules**

- Needs, per car, confirmed module addresses, read-only request formats and reply layouts, with their sources.
- Each new request is added to the read table only with your approval. This is an exception to the batch rule above.
- The 2008 Civic's ABS and airbag may use a Honda protocol this adapter cannot speak.

**Done when:** CAR-39 and CAR-40 pass against a pretend adapter, including wrong device, lost link, short or garbled replies and expired permission.
**Not proven until** tried with your adapter on your car, which needs your separate go-ahead. Unplug it after use.

## 4. Your part, at the same time

| # | Action | Unblocks |
|---|---|---|
| 1 | Photo of each car's diagnostic socket, with no number plate or VIN | Civic decision |
| 2 | Order the parts in section 4.5 of the main plan | Building the car unit |
| 3 | Find someone with automotive electronics experience (D-5) | Electrical review. **This probably takes longest** |
| 4 | CR-V market, engine and gearbox | Its profile |
| 5 | Read and decide on ADR 0004 after CAR-38 | The bench with the transmit build |
| 6 | Permission to flash the two bench boards | The bench itself |

## 5. After this batch

1. **Desk bench** with the real boards: main plan, section 7.1.
2. **Signal work:** CAR-29 definitions, CAR-10 broadcast decoding, CAR-28 signal finder.
3. **Small additions:** PIDs `13`, `1D` and `41`, misfire counts on the live screen, CAR-30 calculated values, CAR-31 MCP tools.

I left these out because none is needed for first contact. The signal finder is also better designed once we have seen a real recording.

## 6. Checks for every package

- `tools/verify-all.ps1` passes, with exact numbers in the pull request.
- Firmware changes compile in all variants, and both listen-only builds still contain no transmit function.
- The read table checksum does not change.
- Each pull request says what was not tested on hardware.

## 7. Decisions

| ID | Question | Recommendation |
|---|---|---|
| **D-11** | Use the passive firmware for the first listening session? It means flashing the car unit again before the first reading session | Yes. It cannot transmit, and most of the path already exists |
| **D-12** | Include CAR-27 now, or after the bench? | Now, but last. Then the first reading session is also useful for finding signals |
