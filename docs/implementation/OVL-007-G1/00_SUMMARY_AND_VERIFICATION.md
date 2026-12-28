# `OVL-007` / `OVL-008` (Gate `G1` Software & Real-Time Firmware Foundation) — Implementation & Verification Summary

- **Branch:** `task/OVL-007-g1-passive-can-acquisition`
- **Base Commit (`main`):** `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`
- **Safety Posture:** Strictly **Gate `G0` (Offline Software)** verified only. **Physical gates `G1`–`G5` remain UNPASSED.** Zero serial ports were opened, zero ESP32 chips were flashed, and zero vehicle connections were made.

---

## 1. Engineering Changes

### Contracts & Hardware Bring-Up Documentation
- **`OVL-WIRE-1` v1.1** ([WIRE.md](../../contracts/WIRE.md)): Added additive passive CAN (`0x05 CanFrameObservation`) and keepalive/loss telemetry (`0x06 ClockHeartbeat`), plus `origin_tag = 2` (`Physical`) and `capability_flags` bit `1` (`PassiveCanListenOnly`) under explicit `max_supported_minor = 1` opt-in so `v1.0` strict parsers remain 100% unchanged.
- **`OVL-CAPTURE-CONTROL-2`** ([CAPTURE_CONTROL_V2.md](../../contracts/CAPTURE_CONTROL_V2.md)): Added closed 12-byte LE + CRC-32C command contract (`StartSyntheticCapture`, `StartPassiveCanListenOnly`, `StopCapture`, `StatusPing`) with zero CAN TX or arbitrary `Send` capability.
- **TJA1051T/3 Bench Bring-Up Guide** ([G1_BENCH_TJA1051T3_GUIDE.md](../../hardware/G1_BENCH_TJA1051T3_GUIDE.md)): Documented soldering checklist, dual physical TX inhibit (`TXD = 3V3`, `S = 3V3` Silent mode), `~60 Ω` 2-node bench termination, `NO_ACK` generator partner wiring, USB Serial/JTAG (`COM5`) decision, female OBD-II `+12V` danger warning, and Gate `G2` isolation prerequisites.

### C++17 Portable Wire & Real-Time Capture Engine
- **`firmware/protocol/`** (`wire_types.hpp`, `wire_codec.hpp`, `wire_codec.cpp`, `protocol_tests.cpp`, `wire_fixture_producer.cpp`): Zero-heap `v1.1` encoders/decoders, `--decode-v11` / `--produce-can` modes, and Python oracle parity (`fixtures/synthetic/wire-v1.1/wire_v11_oracle.py`).
- **`firmware/app/capture/`**:
  - `spsc_ring_buffer.hpp`: Wait-free, zero-heap static lock-free SPSC queue (`2048` frames on target, atomic backpressure `DroppedCount()` + `HighWatermark()`).
  - `capture_control_v2.hpp` / `.cpp`: Incremental byte-fragment parser with magic-prefix resynchronization.
  - `passive_can_session.hpp` / `.cpp`: Batched `4096 B` COBS emitter, `1 Hz` `ClockHeartbeat`, monotonic wire tick saturation across cores, and clean `Stop()` -> `TerminalComplete` with zero silent drops.

### ESP32-S3 Passive CAN Firmware & Bench Generator
- **`firmware/esp32s3_passive_can/`**: Dual-core real-time capture (`Core 1` high-priority `TWAI_MODE_LISTEN_ONLY` with `tx_io = TWAI_IO_UNUSED` stamping `esp_timer_get_time()` at `1 µs` resolution into static `.bss` SPSC ring -> `Core 0` batched `16 KB` USB Serial/JTAG TX at `CONFIG_FREERTOS_HZ=1000`, zero logging in hot path). Compatible with both ESP-IDF `v5.2.7` and `v5.4.5+`.
- **`firmware/esp32_bench_can_generator/`**: Clearly bannered `BENCH-ONLY` ESP32 `TWAI_MODE_NO_ACK` 500 kbps generator for 2-node desk bench verification alongside silent passive Node A.

### Host `.NET 10` Integration (`Core`, `Protocol`, `Adapters.Wire`, `Cli`) + `F-FW2` Fix
- `CanRawEnvelopeV1.cs` (`ovl.can.raw.v1` immutable raw CAN evidence payload, zero external dependencies).
- `WireFrameCodec.cs`, `WireStreamParser.cs`, `CanFrameOptions.cs`, `CanFrameObservationMessage.cs`, `ClockHeartbeatMessage.cs`.
- `WireSessionOptions.cs`, `WireSessionValidator.cs`, `WireObservationSource.cs` (strict `ExpectedOrigin`, `std`/`ext` channel naming, `ClockHeartbeat` ring/TWAI drop deltas recorded as `QualityEvent`s without double-counting or falsifying `Complete`).
- `AcquireCommand.cs` (`F-FW2` `FormatAcquisitionFailure` flattening nested `AggregateException` messages), `CaptureControlV2Request.cs`, `CanBenchAcquisitionWorkflow.cs`, `AcquireCanCommand.cs` (`ovl acquire-can`).

---

## 2. Verification Results (All Run Against Final Code)

| Suite / Tool | Exact Command Summary | Result |
|---|---|---|
| C++17 Protocol (`MSVC 19.44`) | `cmake --build firmware/protocol/build` + `ctest` | **1/1 Passed** (`ovl_wire_unit_tests`) |
| C++17 Capture Engine (`MSVC 19.44`) | `cmake -S firmware/app/capture ...` + `ctest` | **2/2 Passed** (`ovl_firmware_capture_unit_tests` + `ovl_wire_unit_tests`, incl. 50k 2-thread SPSC test) |
| Python v1.0 Golden Oracle | `python -O fixtures/synthetic/wire-v1/wire_oracle.py --verify --verify-native <producer>` | **Exit 0** (`15/15` shared golden vectors) |
| Python v1.1 CAN Oracle | `python -O fixtures/synthetic/wire-v1.1/wire_v11_oracle.py --verify --verify-native <producer>` | **Exit 0** (`10` vectors + `--decode-v11` + `--produce-can`) |
| ESP-IDF `v5.2.7` (`esp32s3_passive_can`) | `idf.py set-target esp32s3 && idf.py build` + `esp_idf_size` | **Compiled 0 errors/warnings** (`0x3f5a0` app `.bin`, `75%` free; stat D/IRAM `112,223 B` / `32.4%`, `233,633 B` free) |
| ESP-IDF `v5.2.7` (`esp32_bench_can_generator`) | `idf.py set-target esp32 && idf.py build` | **Compiled 0 errors/warnings** (`0x285a0` app `.bin`, `84%` free) |
| `.NET 10` Release Build | `dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1` | **Exit 0 — `0 Warning(s), 0 Error(s)`** (all 11 projects) |
| `.NET 10` Release Test Suite (Uncontended) | `dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1 --blame-hang-timeout 60s --verbosity minimal -e OVL_NATIVE_PRODUCER_PATH=<repo>\firmware\protocol\build\ovl_wire_fixture_producer.exe` | **Exit 0 — `448 Passed, 0 Failed, 5 [Explicit] Benchmarks Skipped`** (`Adapters.Wire` 61, `Core` 148, `Desktop` 81, `Protocol` 21, `Storage` 137) |
| Desktop Smoke | `dotnet run --file tests/DesktopReplaySmoke.cs -c Release` | **Exit 0** (`Desktop replay + simulator smoke passed.`) |

*Note:* Temporary ESP-IDF & NMake build directories were removed before commit (`firmware/protocol/build/ovl_wire_fixture_producer.exe` updated cleanly in place). Note also that an earlier concurrent run of `Core.Tests` hit transient lock-wait contention while Ninja compiled ESP-IDF in parallel; when re-run uncontended against the exact final build, all `448/448` tests passed.

---

## 3. Unpassed Physical Hardware Gates

All physical bench & automotive checks remain **unpassed** pending user soldering, multimeter continuity/termination check (`~60 Ω`), electrical review, and explicit hardware checkpoint confirmation:
- **`G1` Bench:** Flash `esp32s3_passive_can` (Node A) and `esp32_bench_can_generator` (Node B), prove zero TX/ACK/error frames on oscilloscope/analyzer, run sustained 500 kbps burst + forced unplug `UnknownTail` check.
- **`G2`–`G5`:** Galvanic isolation, removal of bench `120 Ω` terminators, vehicle stationary testing, commercial OBD-II, enhanced UDS, and scope calibration remain deferred.
