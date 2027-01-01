# ADR 0007 — Japanese and European cars of any make, and a multi-module scan screen

- Status: Proposed — awaiting owner acceptance
- Date: 2026-12-31
- Task: Wave 14, amended by Wave 14B
- Owner decision: the owner asked for protocol support and the `G4` screen to be built together in one offline-verified branch. Building it is not acceptance of this record, and it approves no car test.

## Context

- Only three cars can be chosen. Other 2001-2026 Japanese and European cars use CAN at 500 or 250 kbit/s, or K-line.
- [ADR 0006](0006-detect-can-protocol.md) (accepted) finds the protocol over Bluetooth LE only, with CAN 500 kbit/s only. It says "never 250 kbit/s or K-line".
- The read-only code for other modules (gate `G4`) had no screen.

## Decision (proposed)

### Finding the protocol

- Bluetooth LE and USB adapters select one setting at a time and ask `0100` once per setting: `ATSP6`, `ATSP7`, `ATSP5` (ISO 14230 fast), `ATSP3` (ISO 9141-2). CAN 250 kbit/s (`ATSP8`, `ATSP9`, tried between CAN 500 and K-line) is used only when the person ticks "Also try 250 kbit/s CAN". The winner is confirmed with `ATDPN`. It is not saved.
- J2534, for the generic car only, tries `ATSP6` and `ATSP7`.
- Never `ATSP0` or `ATSPA`. Our own reader and serial Bluetooth adapters do not do this.
- Cars with a fixed protocol (IS250, CR-V) do not change.
- On K-line: no batched requests, no reply-count suffix, at least 150 ms between requests, a 12 s limit for one reply, and test results (mode `06`) are not asked. Each reply line must have a correct header, length and checksum, or it is `Malformed`. A module is named `KLINE:xx`.

### Generic car and make group

- "Generic OBD-II / EOBD Car (Any Make)" asks standard OBD only. It has no car files and no reader profile.
- A person may choose a make group. It is saved in the recording's scenario name and always shown as "chosen by you", never as verified. It decides module names and the scan list.

### Scan list and exclusions

- `BrandSafeModuleCatalog` lists the modules a scan may ask: Toyota/Lexus, Honda/Acura, Mazda/Ford Europe and VAG. Every other group gets engine and gearbox only. The addresses are not checked on any car.
- Five VAG modules do not answer eight above the request address. The guard accepts exactly those listed pairs.
- Never addressed, for **any** make: `780`, `715`/`77F`, `737`/`73F`, `18DA53F1`, `18DAB0F1`, `7DF`; never read: `F190`, `F802`. The task asked for the VAG and Ford/Mazda airbag exclusions per make; applying them to every make is stricter and survives a wrong make choice.
- Without a vehicle definition only fault codes can be read (`19 02 FF`, then `19 04` and `19 06` for at most 16 codes), and only from the chosen list. This includes the one listed module behind the Toyota gateway (`750`/`2A`, tyre pressures).

### Scan screen (car build only)

- Under **Live car**, "Multi-module scan (G4)", with a red parked-car banner, the module list with addresses, and the excluded ones.
- It needs `G4BleEnhancedRead`, `G4UsbObdEnhancedRead` or `G4EnhancedRead`. No button grants them; the screen only copies the details.
- One scan holds the link for at most 30 minutes. Stop keeps what was read. A lost link is not reconnected. Every reply is saved as `ovl.uds.raw.v1`, and the recording opens afterwards.
- CAN speed is chosen by the person (500 or 250 kbit/s). The scan does not search, and it does not use K-line.

### Added by Wave 14B (proposed with the rest)

- **Battery stop.** Before any `G4` reading the adapter's voltage is read once (`ATRV`, or `READ_VBATT`). Below 11.0 V, unless the person ticks "Engine is running", nothing is asked of the car and no recording is made. An adapter that cannot measure does not stop the start.
- **KWP fault codes.** When a module answers `7F 19 11`, `18 00 FF 00` is asked once on it. The guard allows only `18 00 FF 00` and `18 02 FF 00`; `14` (clear) stays refused. The status byte of each code is kept, not interpreted.
- **Standard reads on a `G4` link.** To one addressed module, never `7DF`: mode `01` items `05`, `0C`, `0D`, `0F`, `42`; and, for engine and gearbox addresses only, `03`, `07`, `09 04`, `09 06`, `09 0A`. The scan asks the second group when its checkbox is ticked (on by default).
- **Sensor polling.** Only level 2 or higher signals of the person's own definition pack. The person confirms the pack is for the connected car. A pack bound to a calibration is polled only when `09 04` reports it. A signal without a value is not asked again.
- **Dual-anchor trial.** The one path that asks a level 0 or 1 (candidate) signal: one `21`/`22` signal of one plain-addressed module, in turn with one standard value of the same module, at most 20 pairs and 2 minutes. Only a passed check (all pairs within 1 %, a calibration ID read from the module) can be saved as a pack with that one signal at level 2.

## Alternatives

1. **Adapter's own search (`ATSP0`).** Rejected again, as in ADR 0006.
2. **Ask the person for the protocol.** Few car owners know it.
3. **Keep the VIN to choose the make.** Forbidden.
4. **Probe an address range to find modules.** Rejected: speculative probing is not allowed.

## Consequences and risks

- If accepted, this replaces the "CAN 500 only" and "Bluetooth LE only" limits of ADR 0006.
- A wrong CAN speed can cause bus errors. The default steps therefore use 500 kbit/s and K-line only; the risk remains for a person who ticks the 250 kbit/s option on a silent 500 kbit/s car. An older 250 kbit/s car is not found without the tick.
- A trial sends a request whose meaning is not proven. It is a `21` or `22` read within the same guard, but a real module's reaction to an unknown identifier has not been observed.
- The dual-anchor check needs at least 5 different values of the standard reading; a value that stands still (warm idle) cannot pass.
- K-line cars that need 5-baud KWP (`ATSP4`) are not tried.
- A silent module in a scan may be absent or at another address. The scan proves nothing about it.
- K-line reading, 250 kbit/s, the scan list and the scan itself have only run against pretend adapters. Gates `G1`-`G5` stay unpassed.

## Reconsideration trigger

A car test is planned, a listed address turns out to be another kind of module, or bus errors are seen while the protocol is being found.
