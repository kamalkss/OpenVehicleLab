# Capture Control Contract — `OVL-CAPTURE-CONTROL-2`

This control contract extends `OVL-SYNTHETIC-CONTROL-1` without modifying device-to-host `OVL-WIRE-1` message framing or adding any CAN transmit / arbitrary `Send` capability.

## Request frame (12 bytes LE)

| Offset | Width | Field | Value / Rules |
|---:|---:|---|---|
| `0` | `4` | `magic` | `4F 56 4C 43` (`"OVLC"`) |
| `4` | `1` | `version` | `0x02` (`OVL-CAPTURE-CONTROL-2`) |
| `5` | `1` | `opcode` | Closed allowlist only (see table below) |
| `6` | `1` | `arg0` (`bitrate_code`) | `0` when unused; for `0x02`: `1=125 kbps`, `2=250 kbps`, `3=500 kbps`, `4=1000 kbps` |
| `7` | `1` | `arg1` (`bus_id`) | `0` when unused; for `0x02`: `1..255` |
| `8` | `4` | `crc32c` | CRC-32C (Castagnoli) over bytes `[0..8)`, little-endian |

## Closed opcode table (No CAN TX, No Shell, No GPIO Control)

| Opcode | Name | Constraints | Effect |
|---:|---|---|---|
| `0x01` | `StartSyntheticCapture` | `bitrate_code == 0`, `bus_id == 0` | Starts bounded synthetic capture (`OVL-WIRE-1` `v1.0`) when Idle. |
| `0x02` | `StartPassiveCanListenOnly` | `bitrate_code` in `{1..4}`, `bus_id >= 1` | Starts hardware-passive `TWAI_MODE_LISTEN_ONLY` capture (`OVL-WIRE-1` `v1.1`) when `Idle`. `Hello` is emitted only after driver install, `twai_start()`, and confirmed RX worker start; startup failure latches `Faulted` (emitting `DeviceStatus(Faulted)` when sink writes succeed) without emitting `Hello`. Rejected while active, completed, or faulted. |
| `0x03` | `StopCapture` | `bitrate_code == 0`, `bus_id == 0` | Stops an active capture cleanly, drains buffered frames, emits `DeviceStatus(TerminalComplete)`, and transitions to `Completed` without auto-rearm. |
| `0x04` | `StatusPing` | `bitrate_code == 0`, `bus_id == 0` | Requests an immediate `DeviceStatus` (`OVL-WIRE-1` `v1.1`) telemetry frame in any session state without starting, arming, or auto-retrying capture (see state table below). |

## `StatusPing` (`0x04`) state behavior

`StatusPing` always uses the existing 28-byte `OVL-WIRE-1` `DeviceStatus` payload (`MessageType = 0x03`, `protocol_minor = 1`) and never alters capture ownership or retries a faulted session:

| Session state | `DeviceStatus.device_state` | Counters | State transition |
|---|---|---|---|
| `Idle` | `TerminalComplete` (`3`) | `0` emitted, `0` dropped, `0` HWM | Remains `Idle` (never arms capture) |
| `Starting` | `Running` (`1`) | `0` emitted, `0` dropped, `0` HWM (no `Hello` yet) | Remains `Starting` (never arms a second start) |
| `Capturing` (including `< 1 s` before first `ClockHeartbeat`) | `Running` (`1`) | Current cumulative emitted, known drops, and HWM | Remains `Capturing` (or `Faulted` if pump/write fails) |
| `Completed` | `TerminalComplete` (`3`) | Final cumulative emitted, known drops, and HWM | Remains `Completed` (never auto-rearms) |
| `Faulted` (latched) | `Faulted` (`4`) | Latched cumulative emitted, known drops, and HWM | Remains `Faulted` (never auto-retries) |

## Safety and integrity rules

- Boot always starts **Idle** with TWAI uninitialized and **zero** unsolicited USB wire frames.
- No opcode allows transmitting CAN frames, toggling GPIO pins, erasing/writing flash, or executing host-supplied payloads.
- Malformed magic, unsupported version, unknown opcode, nonzero unused args, invalid bitrate/bus_id, or CRC-32C mismatch are discarded and resynchronized cleanly across arbitrary USB byte fragments.
- CRC-32C detects accidental corruption only; it is not cryptographic authentication.
