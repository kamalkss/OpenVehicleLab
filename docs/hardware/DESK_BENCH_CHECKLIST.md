# Desk bench checklist: car reader

- **Status:** preparation only, 2026-12-22. It permits nothing. Gates G1 to G5 are unpassed.
- **Desk only.** Never connect either board to a vehicle, and keep the OBD plug off the desk.
- Rules: [SAFETY.md](../SAFETY.md). Full test list: [section 7.1](../agents/REAL_VEHICLE_PLAN.md).
- The later car unit: [design](car-unit/CAR_UNIT_HARDWARE_SPEC.md), [pass check worksheet](car-unit/PASS_CHECK_WORKSHEET.md) and [what the PC tests cover](car-unit/BENCH_TEST_MATRIX.md). All unbuilt and unreviewed.
- Where older pages say the second board is a plain ESP32, or that there is only one CAN Pal, this page is right.

## 1. What is already known

A bench on 2026-12-18 used **two ESP32-S3 boards and two CAN Pals**.

| Seen that day | Result |
|---|---|
| Copy of each board's original flash | 16 MB each, checked against the chip, kept outside Git |
| Sender board to listener board, 500 kbit/s | 1,000 frames in 5 s, no gaps, no bus errors |
| Recording on the PC | 1,965 frames, complete |

Not shown: that the listener never transmits. That needs a logic analyser or oscilloscope.

| Board | Firmware since that day | Stage A | Stage B |
|---|---|---|---|
| **1, listener** | `esp32s3_passive_can` | `esp32s3_vehicle_reader`, listen-only build | `esp32s3_vehicle_reader`, transmit build |
| **2, sender** | `esp32_bench_can_generator`, built for the S3 | Unchanged | `esp32s3_pretend_car` |

**Label the boards 1 and 2.** Port numbers change between plug-ins, so never choose a board by its port number alone.

## 2. Decisions needed first

| # | Decision | Needed for |
|---|---|---|
| 1 | Time-limited permission to write **board 1** with the listen-only build | Stage A |
| 2 | A reviewer and the sign-off for the flash tool (see section 6) | Stage A |
| 3 | Who reviews the cut-off circuit (D-5), or a written choice to run Stage B on the desk without it | Stage B |
| 4 | Time-limited permission to write **both boards** | Stage B |

Permission for one board, one image or one stage never covers another.

## 3. Before any power

Both boards unplugged:

- [ ] CANH to CANH, CANL to CANL, GND to GND. Both termination switches ON.
- [ ] CANH to CANL reads 58 to 63 ohm. About 120 means one switch is off or a wire is open. Near 0 means a short.
- [ ] No short between 3V3, 5V, GND, CANH and CANL.
- [ ] GPIO numbers read from the printed labels. Swapped GPIO4 and GPIO5 stopped the last bench.

| CAN Pal pin | Board 1, Stage A | Board 1, Stage B (not reviewed) | Board 2, always |
|---|---|---|---|
| Vcc, GND | 3V3, GND | 3V3, GND | 3V3, GND |
| RX | GPIO4 | GPIO4 | GPIO4 |
| TX | **3V3** | GPIO5, with a 10 kohm pull-up to 3V3 | GPIO5 |
| SLNT | **3V3** | 10 kohm pull-up to 3V3; the ARM switch connects it to the cut-off circuit | GND |

In Stage B the switch's second pole connects GPIO7 to GND when ARM is on. In Stage A leave GPIO5, GPIO6 and GPIO7 empty.

## 4. Stage A: listen only

Board 1 cannot transmit in this stage: its image has no transmit call, and its CAN Pal is wired silent.

- [ ] Write the listen-only image to board 1 only. Keep the hashes of the files that were written.
- [ ] Plug in board 1 alone. **Pass:** it starts once and does not keep restarting.
- [ ] In the car build, choose **Live car**, **Pretend car on the desk**, then Connect. **Pass:** "This car reader firmware is built to listen only, so it cannot ask the car for values."
- [ ] Plug in board 2, then listen for 60 s:

```powershell
dotnet run --project src/OpenVehicleLab.Cli -c Release -- listen-reader --port <board 1 port> --workspace <folder outside Git>
```

  **Pass:** `Complete`, about 9,700 frames (162 a second), 4 different identifiers, `Lost: 0`.
- [ ] Listen again and unplug board 2 halfway. **Pass:** fewer frames and `Lost: 0`, or a stop that names errors on the network. Pulling a cable can cut a frame in half.
- [ ] Listen again and unplug board 1 halfway. **Pass:** `Incomplete`, and the frames received before that are kept.

The app's message appears before the reader starts listening, so on its own it proves only the USB link and the read table.
`listen-reader` cannot ask the reader for a value. It needs a current `BenchPretendCar` permission for board 1 and that exact build.
The app and the command are different builds, so each needs its own entry in the permission file. Both show their build id when refused.

## 5. Stage B: transmit build and pretend car

Only after Stage A passes and decisions 3 and 4 are written down.

- [ ] Write the pretend car to board 2 and the transmit build to board 1. Change board 1's wiring with both boards unplugged, then repeat section 3.
- [ ] ARM off, Connect. **Pass:** the message says its ARM switch is off.
- [ ] ARM on, Connect. **Pass:** the invented values, and one stored code from the engine and none from the gearbox.
- [ ] Step through every fault, number of codes and traffic level with the BOOT button. **Pass:** never a zero, and never "no faults", for a missing answer.
- [ ] Leave it connected with no questions for 10 s, then ask again. **Pass:** it still answers.
- [ ] Pull USB, close the app, let the PC sleep. **Pass:** silent, and the recording is marked incomplete.
- [ ] Busy traffic with requests for one hour. **Pass:** no unexplained loss.
- [ ] 20 connects and stops. **Pass:** 20 clean results.

Tests 1, 2 and 9 in section 7.1 need a logic analyser or a third CAN device as witness.
Without the cut-off circuit, tests 1 and 9 cannot pass, whatever the desk shows.

## 6. The guarded flash tool

Since 2026-12-22 `tools/flash-bench.ps1` accepts both ESP32-S3 boards and ESP-IDF's standard layout. It still needs, for each write:

- the image list (manifest) described in [FIRMWARE_MANIFEST.md](FIRMWARE_MANIFEST.md), made from the exact commit with `tools/new-firmware-manifest.ps1`;
- a verified backup of that board, and an approval that names its USB serial number;
- a reviewer who is not the approver. Nobody is named yet (D-5);
- `GIVEN` in item 16 of the [checkpoint](../tasks/OVL-007-G1-BENCH-CHECKPOINT.md). It reads `NOT GIVEN`.

Both boards have the same chip, so only the USB serial number tells them apart. The tool refuses one device approved as both boards.
`tools/hw-preflight.ps1` checks both boards, so it reports board 2 as blocked during Stage A. That is expected.

## 7. Images checked

Built on 2026-12-22 with ESP-IDF 5.2.7, no warnings. None was written to a board.

| Image | App size | Contains a transmit call |
|---|---|---|
| Reader, listen-only | 260,048 bytes | No |
| Reader, transmit build | 261,088 bytes | Yes |
| Passive listener | 263,776 bytes | No |
| Pretend car | 200,320 bytes | Yes |
| Sender, built for the S3 | 193,152 bytes | Yes |

These were trial builds. Build again from the exact commit that will be written, and record those hashes.

The pretend car now sends without needing an acknowledgement. Before, it would have caused bus errors whenever the
reader was only listening, and one bus error stops the reader. The 2026-12-18 sender already worked this way.
The new setting is compiled and not yet tried on a board.

## 8. Stop at once

Unplug both boards on heat, smell, an unexpected fault, repeated restarts, or any frame that board 1 should not send. Write down what happened before trying again.
Keep photos, logs, backups and recordings outside Git.
