# Synthetic Capture Control - `OVL-SYNTHETIC-CONTROL-1`

This control contract is separate from `OVL-WIRE-1`. `OVL-WIRE-1` remains unchanged and device-to-host only. The control protocol allows exactly one bounded synthetic capture request over the explicitly opened USB Serial/JTAG port; it does not provide a general command channel.

## Request frame

The host sends exactly 10 raw binary bytes. Multi-byte values are little-endian.

| Offset | Width | Value | Meaning |
|---:|---:|---|---|
| 0 | 4 | `4F 56 4C 43` (`OVLC`) | Fixed magic |
| 4 | 1 | `01` | Control protocol version 1 |
| 5 | 1 | `01` | `StartSyntheticCapture` opcode |
| 6 | 4 | CRC-32C | CRC over bytes `[0..6)`, encoded little-endian |

CRC-32C uses the `OVL-WIRE-1` polynomial and initialization/finalization rules. This CRC detects accidental corruption; it does not authenticate the host or device.

Version 1 has no variable fields. The firmware build fixes the synthetic observation count at two for the first experiment. There is no host-provided shell text, GPIO setting, vehicle command, CAN/TWAI command, or arbitrary payload execution.

## State and response

- Boot always starts idle. No capture begins until one complete request with valid magic, version, opcode, and CRC is received.
- Input may be fragmented across USB reads. Invalid input is ignored and cannot start capture.
- The first valid request starts one capture. A later valid request on that boot is rejected; capture never re-arms.
- The target responds only with the existing `OVL-WIRE-1` `Hello`, synthetic observations, and terminal status frames. UART0 diagnostics remain separate.
- A host that receives no valid `Hello` before its acquisition deadline records failure/incomplete evidence. A timeout is never success.
- A new device boot is idle and requires a new explicit host request. Reconnect does not itself send a request.

## Versioning and compatibility

This is a separately named `OVL-SYNTHETIC-CONTROL-1` contract, not an extension of `OVL-WIRE-1` message types, flags, or directions. Future control opcodes or field changes require a documented control-protocol version decision. A host must not infer successful capture from control-write completion; only the validated `OVL-WIRE-1` terminal session and durable SQLite commit establish their respective later stages.

The request is intentionally not a security boundary: any process able to write the selected local COM port can request the fixed synthetic capture. The firmware exposes no other command capability.
