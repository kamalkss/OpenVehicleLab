# Wire Protocol Contract — `OVL-WIRE-1` (v1.0 Accepted Offline / v1.1 G1 Passive CAN Draft)

- **Status:** `v1.0` accepted for `OVL-006` / `OVL-006H-B` (`protocol_minor = 0`). `v1.1` (`protocol_minor = 1`) adds additive passive CAN listen-only capture messages (`0x05`, `0x06`) and `origin_tag = 2` (`Physical`) for Gate `G1` (`OVL-007` / `OVL-008`, bench-only; `G1`–`G5` remain unpassed until hardware verification).
- **Related:** [OVL-006 Task Brief](../tasks/OVL-006.md) · [CAPTURE_CONTROL_V2.md](CAPTURE_CONTROL_V2.md) · [Evidence Contract](EVIDENCE.md) · [Safety Gates](../SAFETY.md)

---

## 1. Design Decision: COBS + `0x00` Delimiter + CRC-32C

We choose **COBS framing with a `0x00` frame delimiter and CRC-32C (Castagnoli)** over length-prefixed framing with a sync magic:
- **Bounded-memory delimiter resynchronization:** Because COBS eliminates `0x00` from encoded bytes, any `0x00` byte unambiguously marks a frame boundary. Console noise, USB fragmentation, or mid-frame corruption discards into a fixed-size state machine and recovers at the next `0x00` without false magic collisions inside payload bytes. Recovery time is linear in discarded bytes until the next `0x00` (not O(1) wall-clock time), and frames lost before resynchronization remain unrecovered.
- **Bounded core parser buffers (zero heap inside codec/parser):** Worst-case encoded frame is 551 bytes (+ 1 delimiter = 552 bytes), requiring ~1.1 KB of static parser frame buffers and **zero** heap allocation inside `firmware/protocol` core codec/parser code. This does **not** represent total ESP32 firmware RAM, stack, USB driver, or RTOS footprint, which remains unmeasured until physical bench verification.
- **Integrity non-claim:** CRC-32C detects accidental transmission corruption only. It is **not** cryptographic authentication, tamper resistance, or proof of physical device identity.

---

## 2. Exact Decoded Frame Layout (`OVL-WIRE-1`)

All multi-byte integers are **explicit little-endian** (no packed-struct serialization).

| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 1 | `protocol_major` | `u8` | Must be `1` (unknown major rejected) |
| `1` | 1 | `protocol_minor` | `u8` | `0` for v1.0 (`v1.0` decoders strictly reject `!= 0`); `1` for v1.1 when caller opts in (`max_supported_minor = 1`) |
| `2` | 1 | `message_type` | `u8` | `0x01`..`0x04` in v1.0; `0x01`..`0x06` in v1.1 (see §4) |
| `3` | 1 | `flags` | `u8` | Reserved bits must be `0` (`0x00` unless message-defined) |
| `4` | 2 | `payload_length` | `u16` LE | `0..512` (`MaxPayloadBytes = 512`) |
| `6` | 2 | `reserved` | `u16` LE | Must be `0x0000` |
| `8` | 8 | `boot_id` | `u64` LE | Opaque per-boot identifier (`!= 0`; change starts new `ClockSegment`) |
| `16` | 8 | `transport_seq` | `u64` LE | Monotonic transport frame sequence per boot (`>= 1`; `0` rejected with `InvalidHeader`) |
| `24` | 8 | `device_ticks` | `u64` LE | Device monotonic clock ticks |
| `32` | `N` | `payload` | `u8[N]` | Message-specific payload (`N = payload_length`, `0 <= N <= 512`) |
| `32+N` | 4 | `crc32c` | `u32` LE | CRC-32C over decoded bytes `[0 .. 32+N)` |

### Resource Bounds
- `HeaderBytes = 32`
- `CrcBytes = 4`
- `MaxPayloadBytes = 512`
- `MaxDecodedFrameBytes = 32 + 512 + 4 = 548`
- `MaxCobsEncodedBytes = 548 + 1 + floor(548 / 254) = 551` (Cheshire-Baker standard COBS with trailing `0x01` on exact 254-byte nonzero runs)
- `MaxWireFrameBytes = 551 + 1 = 552` (including trailing `0x00` delimiter)

---

## 3. CRC-32C & COBS Framing Rules

### CRC-32C (Castagnoli)
- Reflected polynomial: `0x82F63B78` (normal `0x1EDC6F41`)
- Initial value: `0xFFFFFFFF`, reflected input/output, final XOR: `0xFFFFFFFF`
- Known-Answer Test (KAT): ASCII `"123456789"` → `0xE3069283`
- Wire byte order: 4 bytes little-endian appended immediately after payload.

### Framing Pipeline
1. Encode 32-byte header + `N`-byte payload into decoded buffer.
2. Compute CRC-32C over `[0 .. 32+N)` and append 4 bytes LE.
3. Apply standard COBS encoding (guaranteed no `0x00` bytes, max 551 bytes).
4. Append single `0x00` delimiter byte.

---

## 4. Minimal Message Set (v1.0, Device → Host Only)

No arbitrary `Send`, no CAN TX, and no capture-control commands exist in v1.0.

### `0x01` — `Hello` (20 bytes)
Establishes protocol and monotonic clock context before observations.
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 8 | `tick_frequency_hz` | `u64` LE | Must be `> 0` and `<= Int64.MaxValue` |
| `8` | 8 | `resolution_ticks` | `u64` LE | `0` = unspecified; otherwise `<= Int64.MaxValue` |
| `16` | 2 | `capability_flags` | `u16` LE | Bit `0` = synthetic producer, bit `1` = passive CAN listen-only (v1.1+); bits `2..15` reserved (`0`) |
| `18` | 1 | `origin_tag` | `u8` | Must be `1` (`EvidenceOrigin.Synthetic`) in v1.0; `1` or `2` (`EvidenceOrigin.Physical`) in v1.1 |
| `19` | 1 | `reserved` | `u8` | Must be `0` |

### `0x02` — `SyntheticObservation` (12 + `M` bytes, `M <= 500`)
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 8 | `observation_seq` | `u64` LE | Device observation sequence (`>= 1`, independent of `transport_seq`) |
| `8` | 2 | `channel_id` | `u16` LE | Logical channel identifier (`> 0`) |
| `10` | 1 | `format_tag` | `u8` | `1` = `ovl.synthetic.raw.v1` |
| `11` | 1 | `obs_flags` | `u8` | Reserved (`0` in v1.0) |
| `12` | `M` | `raw_payload` | `u8[M]` | Exact immutable raw bytes (`M >= 1`; `M == 8` for `format_tag = 1`) |

### `0x03` — `DeviceStatus` (28 bytes)
Stage-local cumulative counters and terminal summary (never summed as a global deduplicated loss count).
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 8 | `emitted_observations` | `u64` LE | Cumulative observations emitted in this boot |
| `8` | 8 | `dropped_observations` | `u64` LE | Cumulative stage-local drops in this boot |
| `16` | 4 | `queue_high_watermark` | `u32` LE | Peak buffered items observed |
| `20` | 4 | `device_state` | `u32` LE | `1 = Running`, `2 = Stopping`, `3 = TerminalComplete`, `4 = Faulted` |
| `24` | 4 | `reserved` | `u32` LE | Must be `0` |

### `0x04` — `Error` (8 bytes)
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 2 | `error_code` | `u16` LE | Nonzero structured error code |
| `2` | 2 | `detail_code` | `u16` LE | Additional context code |
| `4` | 4 | `reserved` | `u32` LE | Must be `0` |

### `0x05` — `CanFrameObservation` (`v1.1` only, `16 + data_len` bytes)
Passive raw classic CAN observation captured in listen-only mode (`data_len = 0..8`).
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 8 | `observation_seq` | `u64` LE | Device observation sequence (`>= 1`, `<= Int64.MaxValue`) |
| `8` | 2 | `bus_id` | `u16` LE | Logical CAN bus identifier (`>= 1`) |
| `10` | 4 | `can_id` | `u32` LE | `<= 0x7FF` when Extended (`bit 0 == 0`); `<= 0x1FFFFFFF` when Extended (`bit 0 == 1`) |
| `14` | 1 | `can_flags` | `u8` | Bit `0` = Extended ID, Bit `1` = RTR, Bit `2` = Error/BusEvent; bits `3..7` reserved (`0`); RTR + Error invalid |
| `15` | 1 | `dlc` | `u8` | `0..8`; `data_len == 0` when RTR (`bit 1 == 1`), else `data_len == dlc` |
| `16` | `data_len` | `data` | `u8[data_len]` | Exact immutable raw CAN payload bytes |

### `0x06` — `ClockHeartbeat` (`v1.1` only, 32 bytes)
Periodic keepalive and stage-local hardware/ring loss counters during active passive CAN sessions.
| Offset | Width | Field | Type | Rules |
|---:|---:|---|---|---|
| `0` | 8 | `emitted_observations` | `u64` LE | Cumulative observations emitted in this boot |
| `8` | 8 | `dropped_ring_frames` | `u64` LE | Cumulative software SPSC ring-buffer drops observed before encoding |
| `16` | 4 | `twai_rx_missed_count` | `u32` LE | Cumulative ESP32 TWAI hardware RX-FIFO missed frames |
| `20` | 4 | `twai_rx_overrun_count` | `u32` LE | Cumulative ESP32 TWAI hardware RX FIFO overruns |
| `24` | 4 | `twai_bus_error_count` | `u32` LE | Cumulative ESP32 TWAI bus errors observed passively |
| `28` | 4 | `queue_high_watermark` | `u32` LE | Peak ring-buffer occupancy observed |

---

## 5. Strict Validation Order & Incremental Parser Lifecycle

```text
[Byte Fragments] --> WireStreamParser (static 551B buffer)
  1. Enforce encoded limit (<= 551B before 0x00); oversize enters DiscardingUntilDelimiter state
  2. On 0x00 delimiter: COBS decode into static 548B buffer (reject malformed COBS code bytes)
  3. Verify decoded length >= 36 (32B header + 4B CRC)
  4. Validate payload_length <= 512 and decoded_length == 32 + payload_length + 4
  5. Verify CRC-32C over [0 .. 32+payload_length) matches trailing u32 LE
  6. Validate protocol_major == 1, protocol_minor == 0, flags == 0, reserved == 0, boot_id != 0, transport_seq >= 1
  7. Validate message_type (0x01..0x04) and message-specific payload length & reserved fields
  8. Emit defensively-copied owned message (next frame never mutates prior emitted payloads)
```

Empty `0x00` delimiters (leading/repeated sync bytes) are skipped without error; malformed frames increment observable error counters and resynchronize cleanly at the next `0x00`.

### Explicit End-of-Stream Completion (`CompleteStream`)
Stream callers must invoke `CompleteStream` when the underlying byte stream reaches EOF:
- On an empty or cleanly `0x00`-terminated stream (or repeated `CompleteStream` calls), `CompleteStream` returns `false` with no error.
- If trailing partial bytes remain buffered without a terminating `0x00`, `CompleteStream` returns `true` with `TruncatedFrame`, increments `ErrorCount`, and clears internal state.
- If the parser is discarding an unterminated oversize frame (`> 551` bytes without `0x00`), `CompleteStream` returns `true` with `FrameTooLarge`, increments `ErrorCount`, and clears internal state.

### Framing vs. Session Semantics Boundary
`WireStreamParser` / `ovl::wire::StreamParser` validates **individual frames** (COBS, bounds, CRC-32C, header fields, and per-message payload invariants). **Session-level semantics** — `Hello` handshake ordering, single boot identity per clock segment, strictly contiguous `transport_seq` and `observation_seq` starting at `1`, non-decreasing checked `device_ticks`, monotonic cumulative `DeviceStatus` counters (`emitted_observations`, `queue_high_watermark`, `Running -> Stopping -> TerminalComplete`), device-reported loss preservation (`QualityEvent`), `Error` handling, and mandatory `DeviceStatus(TerminalComplete)` termination — are enforced by the production software adapter (`OpenVehicleLab.Adapters.Wire.WireObservationSource`) and independently exercised by the test-only `WireMappedCoreSource` in `OpenVehicleLab.Protocol.Tests`.

### Finite Synthetic Stream EOF (`OVL-006B`) vs. Future Physical USB Lifetime (`OVL-006H`)
In `OVL-006B` software-only full-boot mode, a valid acquisition requires `DeviceStatus(TerminalComplete)` followed by a clean underlying stream EOF (`CompleteStream == false`). A future physical USB transport (`OVL-006H`, not yet authorized) may remain electrically open after a logical capture terminates; `OVL-006H` must therefore separate logical capture boundaries (`DeviceStatus(TerminalComplete)` or explicit host stop) from physical port disconnect/EOF, never silently re-arming or reusing a faulted/completed `WireObservationSource`.

---

## 6. Clocks, Sequences & Loss Semantics
- `boot_id`, `transport_seq`, `observation_seq`, `device_ticks`, and recorder `AppendIndex` remain strictly independent.
- Checked conversion is required when mapping unsigned `u64` wire fields (`device_ticks`, `tick_frequency_hz`, `observation_seq`) into signed `Int64` Core fields; values `> Int64.MaxValue` are rejected, never silently wrapped.
- A missing `transport_seq` indicates transport-level loss (unknown exact observation count) and never fabricates exact observation loss counts. A stream ending without `DeviceStatus(TerminalComplete)` leaves an `UnknownTail`.

---

## 7. Independent Verification (Software-Only / Desktop-Native)
- **Shared 15-vector golden corpus (Python 3 stdlib oracle):** `python3 -O fixtures/synthetic/wire-v1/wire_oracle.py --verify` and `--verify-native <binary>` (validates all 15 vectors against the compiled native C++ decoder).
- **Native C++17 build, unit/fuzz tests & Linux sanitizers:** `cmake -S firmware/protocol -B <build>` + `ctest` (plus AddressSanitizer + UndefinedBehaviorSanitizer on `ubuntu-latest` CI). These verify desktop-native C++17 portability and memory safety — they are **not** ESP32-S3 hardware, ESP-IDF, or USB-transport measurements.
- **.NET portable library & bidirectional C++ ↔ C# interop:** `dotnet test tests/OpenVehicleLab.Protocol.Tests` verifies C++ → C# → `OpenVehicleLab.Core` evidence assembly AND reverse C# encoder → native C++ `--decode` interoperability.
- **Test-only environment variable trust model:** `OVL_NATIVE_PRODUCER_PATH` is a test-runner convenience pointing to a trusted local or CI-built `ovl_wire_fixture_producer` binary; it is never used in production libraries (`OpenVehicleLab.Protocol` has zero process/file/OS dependencies).
