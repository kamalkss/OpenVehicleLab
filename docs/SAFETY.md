# Safety case — Gate G0 accepted (offline only); physical gates G1–G5 unpassed

Experimental diagnostic research, not certified automotive equipment. Software tests cannot establish electrical safety or roadworthiness.

| Gate | Status | Required evidence |
|---|---|---|
| G0 Offline | **Accepted (2026-12-08)** | Synthetic-only CLI; no serial access; deterministic replay and explicit gaps (G0_EVIDENCE_CHECKLIST.md) |
| G1 Bench | Unpassed | Exact board schematic/pinout, compatible power and transceiver, controlled isolated bench termination, independent CAN observation |
| G2 Vehicle passive | Unpassed | Exact wiring verified, competent electrical review, high-impedance interface without added termination, protected/isolation design, hardware TX inhibit across boot/reset/power loss, independent listen-only verification |
| G3 Read-only OBD | Unpassed | Explicit review, exact protocol/capabilities and reference instrument, conservative limits, stationary controlled test, no arbitrary commands; disconnect and fault behavior verified |
| G4 Enhanced diagnostics | Unpassed | Exact ECU applicability, documented read semantics and scaling, reference cross-check; no speculative probing |
| G5 Scope | Unpassed | Correct sensor/circuit, protected automotive scope/probes, safe measurement review, known-good reference and uncertainty |

All physical gates (`G1`–`G5`) remain unpassed. Passive means no ACK, error or data frames from our node. Read-only diagnostic requests still transmit. Standby can suppress RX too; review the exact physical inhibit circuit. Unexpected controller error, power fault, cable problem or vehicle warning: stop, return to bench. No indefinite retries or automatic re-arm. No unprotected development board on vehicle, no driving tests in MVP. No safety-critical actuation, arbitrary raw CAN transmission, security access, emissions defeat, flashing or DTC clearing in MVP. Clearing is a state change that can destroy evidence. Later legitimate service functions require independent review and authorization. AI accesses stored evidence only, no remote control.

Threat cases: malformed messages, transport interruption, reset, queue overflow, disk full, stale data, unexpected TX, invalid capability, ECU mismatch, replay opening hardware, AI transmission attempt, unsafe archive import. Keep bench and simulation evidence distinct. Record gate evidence locally, including device revision. Never claim simulation as vehicle testing.

## Recording broadcasts with our own car reader (CAR-27)

`OVLB 1` lets our reader pass on the frames it receives. It adds no request, sends nothing on the car's network and works with the transmitter off. The app refuses to send it to any commercial adapter. Broadcasts keep the reader's own clock and are never aligned with the PC clock. Every loss that is found, on the board, on the link or in the app, is recorded and makes the session incomplete. This has been tested on the PC only and does not change any gate.

## Bluetooth adapter (commercial ELM327 type)

A commercial adapter is powered by the car's socket, so even checking it is a `G3` activity and needs the same explicit owner authorization. Before the first test follow the first-test card. The app limits what it asks; it cannot limit what the adapter's closed firmware does.

## USB OBD-II adapter (commercial)

A commercial USB adapter follows the same rules as the Bluetooth one above: checking it is already a `G3` activity, and the app limits only what it asks, not what the adapter's closed firmware does. The adapter needs a real USB serial number; an unserialized cable is refused. Some makers give every unit the same serial number, so the number alone does not prove which adapter it is. The app tries only four fixed speeds between the PC and the adapter (115200, 38400, 500000 and 2000000 baud) and these speeds are not the car's network speed. For a car whose protocol is unknown it also looks for that protocol (next but one section). This route has been tested with a pretend adapter only.

## Bluetooth LE OBD-II adapter (commercial, no COM port)

A Bluetooth LE (BLE) adapter follows the same rules as the two above: checking it is already a `G3` activity, and the app limits only what it asks, not what the adapter's closed firmware does. More rules apply because there is no port:

- The app searches the air for 8 seconds, only when Search is pressed, and connects to nothing while it searches (owner's decision, 2026-12-23; before that only devices paired in Windows were listed). An adapter found this way need not be paired. The list also shows other people's devices, so choose your own. A device that changes its address is refused. A paired device that was paired again must be chosen again.
- Its Bluetooth address is its identity. The address stays on this PC: it is shown only under "Details" in the permission panel, never in the list, a recording or a shared summary. An address can be copied by another device, so it does not prove which adapter answered.
- The permission and the device are checked before a link is made, before it connects and after it has connected. Only then is anything written.
- The app writes only to four reviewed services: `FFF0`, `FFE0`, `18F0` and Nordic UART. Other products use some of these too, so choose the right device. A device with none of them is refused.
- If the link is lost, or the adapter sends more than the app can hold, the session stops and is recorded as incomplete. The app never reconnects by itself.

This route has been tested with a pretend adapter only.

## A car whose protocol is unknown, and the generic car

The Civic profile and the "Generic OBD-II / EOBD Car (Any Make)" select no protocol. [ADR 0006](adr/0006-detect-can-protocol.md) (accepted 2026-12-28) allows looking for it over Bluetooth LE with CAN 500 kbit/s only. [ADR 0007](adr/0007-universal-jp-eu-protocols-and-g4-ui.md) (**proposed, not accepted**) widens this, and the code already does:

- Bluetooth LE and USB adapters select `ATSP6`, `ATSP7`, `ATSP5` and `ATSP3` in turn and ask `0100` once on each. `ATSP8` and `ATSP9` (CAN 250 kbit/s) are added only when the person ticks "Also try 250 kbit/s CAN". J2534 tries `ATSP6` and `ATSP7`, for the generic car only. The winner is confirmed with `ATDPN` and not saved.
- Never `ATSP0` or `ATSPA`. Our own reader and serial Bluetooth adapters never look for a protocol.
- **Risk before any car test:** with the 250 kbit/s option ticked, on a silent 500 kbit/s bus the app goes on to 250 kbit/s, and a wrong speed can cause bus errors.
- On K-line there is no batching and no reply-count suffix, requests are at least 150 ms apart, one reply may take up to 12 s, and mode `06` is not asked. A reply line with a wrong header, length or checksum is `Malformed`.
- The make group of a generic car is the person's choice. It is shown as "chosen by you" and is never treated as verified. The VIN is never asked.

All of this has been tested with pretend adapters only and approves no gate.

## SAE J2534 Pass-Thru adapter (commercial, car build only)

A J2534 interface is driven by its maker's Windows driver, a DLL that runs inside the app. Checking it is already a `G3` activity, and the app limits only what it asks, not what the driver or the interface's firmware does. Loading a driver runs its code with your user rights, so install only the maker's own.

- **Read only.** The app looks up only the J2534 functions for reading. It never looks up programming voltage or periodic messages, has no pin switching, and uses only these I/O controls: read voltage, clear the two buffers and the two K-line wake-ups. Before any bytes reach the driver, a second check allows only approved read requests sent to all modules at once: on CAN 500 kbit/s (11-bit or 29-bit) or K-line.
- **The driver file is the identity.** A permission names the SHA-256 of the DLL, not its name or place. The file is compared again when opening and cannot be changed while it is in use. This does not cover other files the driver loads, and it does not tell two interfaces that use the same driver apart.
- **64-bit J2534 04.04 only.** A 32-bit driver, a 05.00 driver (a different programming interface), a missing file or a file on a network share is listed with the reason and never loaded.
- Listing reads the registry and the driver files. It loads no driver and touches no device.
- **Checking** opens the interface, reads its versions and the voltage it measures, and closes it. It never connects to the car's network.
- Reading has the same red banner, time limit, low-battery stop and event marks as the other commercial adapters. A lost interface ends the recording; the app never reconnects by itself.
- Gaps: on 29-bit CAN only modules at ten usual addresses are heard. This route does not read K-line for any car.

This route has been tested with a pretend driver only; no vendor driver has been loaded.

## Reading other modules (gate G4, not reviewed) — note for the owner to review

The code can read fault details and data blocks from modules that standard OBD does not reach, through a J2534 interface and through an ELM327-type Bluetooth LE or USB OBD-II adapter. In the car build one screen uses them for fault codes only (below); no command does. Gates G1 to G5 stay unpassed, and they have only run against a pretend driver and pretend adapters. The points below are about the J2534 route; the ELM327 differences follow them.

- It needs its own permission, `G4EnhancedRead`, and only the car build accepts it. No `G3` permission covers it, and the Allow button does not grant it.
- Data values need a vehicle definition that fits the chosen car, with signals of level 2 or higher, and only what such a signal names is asked. The fault scan needs no definition (see below).
- Services: `0x19` (sub-functions 01, 02, 04, 06, 0A, 42, 55), `0x21`, `0x22`, the two KWP reads `18 00 FF 00` and `18 02 FF 00`, and the few standard OBD reads listed below, always to one addressed module. Never `22 F190` or `22 F802` (the VIN). Everything else is refused: no clearing, sessions, security access, writing, actuator control, routines or downloads.
- Never addressed, whatever make is chosen: the airbag modules (`780`, VAG `715`/`77F`, Ford and Mazda `737`/`73F`, Honda `18DA53F1`), the Honda multi-purpose camera (`18DAB0F1`) and the broadcast address `7DF`.
- A module that is silent twice in a row is not asked again in that session. A read that is refused as unsupported or locked is not repeated.
- Open point: behind a Toyota gateway (`0x750` with a second address byte) the sub-addresses that must stay excluded are not listed yet. Only addresses that a definition names, or the one listed tyre-pressure module (`750`/`2A`), are used.

### Through a Bluetooth LE or USB OBD-II adapter (car build only, checked offline only)

- Permissions are `G4BleEnhancedRead` (Bluetooth LE) and `G4UsbObdEnhancedRead` (USB). Only the car build accepts them, no `G3` permission covers them, `G4EnhancedRead` stays for J2534 only, and no button grants them. A paired Bluetooth (COM port) adapter has no such permission.
- These links have their own last check before the wire. It allows a short list of adapter settings (never `ATSP0`, so the adapter never searches for a protocol), the address of one allowed module, and `0x18`, `0x19`, `0x21`, `0x22` and standard reads that pass the same check as J2534. The `G3` check is unchanged.
- A live value is asked only if the definition names it (level 2 or higher).
- **Wider than the J2534 route:** the stored fault codes of a module can be read (`19 02 FF`, then `19 04` and `19 06` for at most 16 codes) at any allowed address, even one the definition does not name. Behind a `0x750` gateway the definition, or the scan list, must still name it.
- A module setting that the adapter does not answer with `OK`, a missing prompt or a lost link ends the reading. Nothing is asked at the adapter's default address, and the app never reconnects.
- Silent modules and refused reads are set aside as above.
- Not known, because it has not run on an adapter: whether ELM327 firmware sends ISO-TP flow control correctly to a `0x750` sub-address, whether copies accept every setting (one that answers `?` cannot be used), and whether long replies fit the Bluetooth LE limits. 125 kbit/s is not supported.

### Multi-module fault scan (car build only, ADR 0007 proposed)

- **Live car** → "Multi-module scan (G4)". It reads fault codes, saved values and extended data of the modules listed for the chosen make group, and nothing else. A group without a list gets engine and gearbox only. No address range is probed.
- Five VAG modules answer on an address that is not eight above the request; only those listed pairs are accepted.
- It needs a `G4` permission written by hand. No button grants it.
- One scan lasts at most 30 minutes. It never reconnects. A module that refuses with `0x33` is shown as blocked by the security gateway and is not asked again.
- The listed addresses are not checked on any car. A module without an answer proves nothing about the car.
- It has run against pretend modules only. Gate G4 stays unpassed.

Added by Wave 14B, also against pretend adapters only:

- Before any `G4` reading the battery voltage is read once; below 11.0 V with the engine off nothing is asked of the car.
- Standard reads allowed on a `G4` link: mode `01` items `05`, `0C`, `0D`, `0F`, `42`; on engine and gearbox addresses also `03`, `07`, `09 04`, `09 06`, `09 0A`. Never `09 02`, never `7DF`.
- **Enhanced sensors** polls only signals at level 2 or higher from the person's own pack, for at most 30 minutes.
- **Verify 1 candidate signal** is the only way a level 0 or 1 signal is asked: one signal, one standard value of the same module, at most 20 pairs and 2 minutes. It promotes nothing unless every pair agrees within 1 %. The guard, the exclusions and the permission are the same as for every other `G4` read.

## Allow button (car build only)

In the car build, a click on **Allow** can write the local permission file described below ([ADR 0005](adr/0005-allow-button-writes-the-permission.md), accepted by the owner on 2026-12-23). Before that the file could only be written by hand.

- The click works only after two ticks: the device is yours, and the car is parked with the handbrake on and nobody will drive. Enter does not press it.
- One permission names one device and one build, and ends after 4 hours. The app never renews it. **Remove permission** ends it at once, but not while something is connected.
- The command-line tool, the MCP server and the ordinary app cannot write it.
- All checks before, during and after opening stay the same. The button approves no gate and does not replace the owner's yes for the first test on a real car (D-13).

## Step-by-step connection (car build only)

**Live car** opens with a wizard for Bluetooth LE, Bluetooth and USB adapters. The separate screens are under **Manual connection**. The wizard uses the same search, permission, checks and commands as those screens, and adds these stops:

- It connects only after a click: **Allow** or **Check adapter** for the adapter, **Start reading** for the car.
- Below 11.0 V with the engine off it does not ask the car anything (owner decision 2026-12-25; it was 12.0 V). A battery that low is already well discharged, and a long reading with the ignition on lowers it further. A check older than 5 minutes is repeated before a reading with the engine off.
- A reading ends by itself: after 2 to 5 minutes with the engine off, after 10 minutes with the engine running. **Stop** is always in view. It saves and disconnects.
- After a lost link it never reconnects by itself. After the second loss it ends the visit.
- During a reading the app asks Windows not to go to sleep. Closing the lid can still do that.
- It remembers the chosen car on this PC, never the adapter.

It has been tested with pretend adapters only. It approves no gate and does not replace the owner's yes for the first test on a real car (D-13).

## Installing the car app

The setup program ([guide](setup/INSTALL.md)) is built by [`tools/build-installer.ps1`](../tools/build-installer.ps1). It holds the car version, installs for one Windows user under `%LOCALAPPDATA%\Programs\OpenVehicleLab Car` without administrator rights, opens no port and never writes, reads or removes a permission. It is not signed, and nothing has been released.

From a source folder, `Install car app.cmd` runs [`tools/install-car-app.ps1`](../tools/install-car-app.ps1). It builds the car version from this folder and puts it under `%LOCALAPPDATA%\Programs\OpenVehicleLab`, for this Windows user only.

- It opens no port and never writes, reads or removes a permission. An installed update needs a new click on **Allow**, because a permission names one build.
- It asks first when the project is changed, is not the newest `main`, or cannot be compared with it. The version and commit are in the window title.
- It needs no administrator rights. `-ExecutionPolicy Bypass` counts for this one script only and changes no Windows setting.

## Local open authorization (SB05)

`ovl acquire` and `ovl acquire-can` deny every physical open by default. Before any serial adapter is constructed, a shared pre-open gate loads a per-user policy file named `open-authorization.v1.json` from the `OpenVehicleLab` folder under the user's local application data (`%LOCALAPPDATA%`). The file lives outside Git and the loader refuses any path inside a Git working tree; this Markdown is never a grant. Each grant names one scope (`SyntheticUsb`, `G1CanListenOnly`, the car-build scopes `BenchPretendCar`, `G2CarListen` and `G3CarRead`, the Bluetooth adapter scopes `G3BluetoothAdapter` (check the adapter only) and `G3BluetoothRead` (read a parked car), the USB adapter scopes `G3UsbObdAdapter` (check the adapter only) and `G3UsbObdRead` (read a parked car), the Bluetooth LE scopes `G3BleAdapter` (check the adapter only) and `G3BleRead` (read a parked car), the J2534 scopes `G3J2534Adapter` (check the interface only) and `G3J2534Read` (read a parked car), the `G4` scopes under "Reading other modules", or the reserved `G2Reserved`; scopes never imply one another), a device role (`UsbCaptureBridge`, `BluetoothSerial` for a paired adapter with a COM port, `UsbObdAdapter` for a commercial USB adapter, `BluetoothLeGatt` for a Bluetooth LE adapter, or `J2534PassThru` for a J2534 driver, whose identity is the version and SHA-256 of its DLL; a `UartLogBridge` is log-only and never opens for capture). The device itself must also be of that kind, whatever the grant says: a USB serial cable is a log bridge under every scope except the two USB adapter scopes, and our own board is never a USB adapter. A grant also names an opaque device identity, the build id it was reviewed for, a reviewer label and an issue time with an optional expiry (at most 24 hours; an omitted expiry means issue time plus 1 hour). The file is strict: an unknown or duplicate property, or two grants for the same scope, device and build, makes the whole file invalid. The build id covers every OpenVehicleLab assembly in the process, so a changed build needs a new grant. The device identity is a real USB serial number read from the devices Windows reports as present now (a device without one is refused); for a Bluetooth adapter it holds the device's address instead. Also, the device's last-arrival time must be available so a replug is detected; a Bluetooth LE adapter found by search has none, so its address is compared again after connecting instead. A missing, malformed, expired or mismatched policy, an absent or ambiguous endpoint, or a changed device arrival denies the open, and the denial reason is printed without opening anything. Choosing a port only names a candidate; a matching, current, build-bound grant approves it, and the grant must still be valid when the longest possible run would end (a run that would outlast the grant is denied, never shortened). The endpoint, grant and clock are revalidated before the adapter is created, immediately before it is opened and immediately after it is opened; a change after opening closes the port without reading or writing. Replay, inspect and export never receive a transport factory. A G1 or G2 grant does not change gate status; gates are recorded only through the gate review.
