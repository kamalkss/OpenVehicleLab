# 07 · Firmware and ESP32 Integration

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Paths use `FW = firmware/`, `CLI = src/OpenVehicleLab.Cli/`, `W = src/OpenVehicleLab.Adapters.Wire/`, `PT = tests/OpenVehicleLab.Protocol.Tests/`, `WT = tests/OpenVehicleLab.Adapters.Wire.Tests/`. Compare [WIRE.md](../contracts/WIRE.md), [SYNTHETIC_CONTROL.md](../contracts/SYNTHETIC_CONTROL.md), and [OVL-006H-B.md](../tasks/OVL-006H-B.md).

## Embedded & host USB acquisition architecture

```mermaid
flowchart LR
    HOST["CLI ovl acquire --port COMn"] -->|"1. Open SerialPort & check BytesToRead==0"| RS["ReadSignalingStream + WireObservationSource"]
    RS -->|"2. RecordingCoordinator + SQLite Created/Recording"| TR["SyntheticControlRequest (10B OVLC + CRC-32C)"]
    TR -->|"USB Serial/JTAG (COM5)"| GATE["CaptureTriggerGate (app_main.cpp)"]
    GATE -->|"One-shot StartCapture"| SESS["SyntheticCaptureSession::RunOnce (seed=1, 2 obs)"]
    SESS -->|"OVL-WIRE-1 COBS + CRC-32C"| RS
    ESP["ESP-IDF UART0 console (COM6)"] -.->|"Isolated log stream"| LOG["Boot & FreeRTOS stack/heap logs"]
```

* **Portable protocol library (`FW/protocol/`):**
  * Pure C++17 (`ovl_wire`, zero heap allocation, `noexcept` status codes) implementing CRC-32C (`crc32c.cpp`), standard COBS (`cobs.cpp:5-106`), and explicit little-endian `OVL-WIRE-1` frame codec + `StreamParser` (`wire_types.hpp:9-107`, `wire_codec.cpp:15-458`).
  * `StreamParser` (`wire_codec.cpp:394-458`) enforces `kMaxCobsEncodedBytes = 551` before discarding oversize frames cleanly until the next `0x00` delimiter, matching C# `WireStreamParser` (`src/OpenVehicleLab.Protocol/Parsing/WireStreamParser.cs:10-116`).
* **Target-independent capture state machine (`FW/app/capture/`):**
  * `CaptureTriggerGate` (`capture_trigger.cpp:29-82`) scans arbitrary USB byte fragments for the 10-byte `OVL-SYNTHETIC-CONTROL-1` frame (`"OVLC"`, version `1`, opcode `1`, CRC-32C LE), resynchronizing overlapping magic prefixes cleanly on mismatch (`lines 61-82`). Once triggered (`triggered_ = true`, `line 57`), all subsequent valid frames return `CaptureTriggerResult::RejectedRepeated`.
  * `SyntheticCaptureSession::RunOnce` (`synthetic_capture_session.cpp:101-285`) enforces single-execution (`CaptureState::Idle` -> `Running` -> `Completed | Faulted`), verifies non-zero `boot_id`, clock frequency `<= INT64_MAX`, non-decreasing clock ticks (`ReadMonotonicTicks`, `lines 30-50`), generates SplitMix64 seed-1 synthetic observations (`lines 10-24, 179-189`), emits `Hello` + `SyntheticObservation`s + `DeviceStatus(TerminalComplete)` (skipping `TerminalComplete` on any failure/cancellation), and calls `sink.Flush()`.
* **ESP32-S3 firmware target (`FW/esp32s3_synthetic/`):**
  * `esp32s3_synthetic/components/ovl_protocol/CMakeLists.txt` and `ovl_capture/CMakeLists.txt` compile `FW/protocol/src/*` and `FW/app/capture/src/*` directly with `-std=c++17 -Wall -Wextra -Werror` (zero code duplication).
  * `sdkconfig.defaults:1-7` configures `CONFIG_IDF_TARGET="esp32s3"`, `CONFIG_ESPTOOLPY_FLASHSIZE_16MB=y`, `CONFIG_ESP_MAIN_TASK_STACK_SIZE=8192`, `CONFIG_ESP_CONSOLE_UART_DEFAULT=y`, `CONFIG_ESP_CONSOLE_SECONDARY_NONE=y` (keeping ESP-IDF console logs off USB Serial/JTAG), and disables C++ exceptions/RTTI.
  * `app_main.cpp:44-187` installs `usb_serial_jtag_driver` (`tx_buffer_size = 2048`, `rx_buffer_size = 256`), generates a non-zero 64-bit `boot_id` from `esp_random()` (`lines 93-98`), logs FreeRTOS stack high-watermark and 8-bit heap bounds via `ESP_LOGI` (`lines 100-114`), and stays idle until a valid `OVLC` trigger arrives.
* **Host CLI USB acquisition & verification (`CLI/Commands/`):**
  * `AcquireCommand.cs:62-125` refuses non-Windows hosts, non-explicit port names, unenumerated ports (`SerialPort.GetPortNames()`), and non-zero `serial.BytesToRead` without discarding stale bytes. It sets `DtrEnable = false`, `RtsEnable = false`, `DiscardNull = false`, `WriteTimeout = 2000`, and a 30s `CancellationTokenSource` wired to `IdempotentTransportCloser` (`serial.Dispose`).
  * `UsbSyntheticAcquisitionWorkflow.cs:37-190` coordinates `RecordingCoordinator` + `ReadSignalingStream` + `WireObservationSource` (`CompletionPolicy = TerminalMessage`, `ReadBufferBytes = 256`, `LeaveStreamOpen = true`), writes the 10-byte `SyntheticControlRequest`, and cleans up with `EffectiveCleanupDeadline = 10 s` preserving primary and cleanup errors.
  * `PersistedAcquisitionVerifier.cs:13-140` validates persisted SQLite inspection, reopened raw observations, `V1` decoded values (`1432.5 rpm`, `81.9 degC`), and `ReplayEngine` summary parity.
  * **Hardware status at `ea73ebd`:** Physical COM opening, flashing, and board execution remain **blocked** (`OVL-006H-B.md:44-60`). Host-native C++ tests and ESP-IDF CI build (`48823844932`) were not re-executed in this Windows worktree (`cmake` and `python` are not on `PATH` here, and ESP-IDF runs in Docker/CI).

## Findings

### F-FW1 · Unverified ESP32-S3 hardware flash/PSRAM configuration (`16 MB`) and fixed 400 ms USB write-stall latch in `app_main.cpp`

* **Severity:** Medium · **Confidence:** High · **Disposition:** `Blocked` / `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `FW/esp32s3_synthetic/sdkconfig.defaults:2`, `FW/esp32s3_synthetic/main/app_main.cpp:21, 68-80, 168-176`, `FW/app/capture/src/synthetic_capture_session.cpp:70-99`.
* **Source evidence:**
  * `sdkconfig.defaults:2` hardcodes `CONFIG_ESPTOOLPY_FLASHSIZE_16MB=y`, while `docs/tasks/OVL-006H-B.md:45` and `docs/research/PRACTICAL_ACQUISITION_AND_HARDWARE_PREFLIGHT.md:36-37` record that exact module flash capacity (`N16R8` vs `N8`/`N4`) and PSRAM mode remain physically unconfirmed.
  * `app_main.cpp:21,73,172` sets `kWriteTimeoutTicks = pdMS_TO_TICKS(100)` (`100 ms`) and `cfg.max_zero_progress_retries = 4U`, giving a `400 ms` USB CDC TX stall budget (`synthetic_capture_session.cpp:83-89`) with `cancel_requested = nullptr` (`line 175`). If a host momentarily stalls draining USB Serial/JTAG beyond `400 ms`, `WriteFrame` aborts with `WriteStalled` and `trigger_gate` remains permanently triggered for that boot.
* **Reproduction procedure:** Software reproduction via `CaptureTests` (`stall_after_writes`) confirms `WriteStalled` after 4 zero-progress writes; physical flash/USB behavior requires hardware checkpoint authorization.
* **Expected vs Actual behaviour:**
  * *Expected:* Exact hardware flash ID verified read-only (`esptool flash_id`) before flashing; USB CDC write-timeout/retry margins measured on physical Windows USB Serial/JTAG.
  * *Actual:* `16 MB` flash size is an unverified compile-time assumption and `400 ms` USB stall tolerance is unmeasured on physical silicon.
* **Consequences:** Flashing a `16 MB` image onto a smaller flash module fails or corrupts boot; transient Windows host USB scheduling delays > `400 ms` abort the one-shot capture until reset.
* **Recommendation:** Keep physical flashing blocked until the 12-item `OVL-006H-B` checkpoint is confirmed; measure `usb_serial_jtag_write_bytes` behavior during the authorized Gate `G1`/USB bench test.
* **Dependencies:** Explicit owner confirmation of `OVL-006H-B` checkpoint.
* **Acceptance criteria:** `esptool flash_id` matches `sdkconfig.defaults` and `OVL-006H-B` physical USB acquisition + forced-disconnect checks pass.

### F-FW2 · `AcquireCommand` prints only top-level `AggregateException.Message` on compound workflow/cleanup failure

* **Severity:** Low · **Confidence:** High · **Disposition:** `Confirmed by source` (open at `ea73ebd`)
* **Affected files & symbols:** `CLI/Commands/AcquireCommand.cs:191-195`, `CLI/Commands/UsbSyntheticAcquisitionWorkflow.cs:192-205`.
* **Source evidence:**
  * `UsbSyntheticAcquisitionWorkflow.cs:194-197, 202-205` wraps primary + cleanup exceptions in `AggregateException("Acquisition failed and one or more cleanup operations also failed.", ...)`.
  * `AcquireCommand.cs:191-195` catches `AggregateException` and logs only `ex.Message`, omitting `ex.Flatten().InnerExceptions` messages needed to diagnose whether failure was cancellation, transport close failure, or recorder drain timeout.
* **Reproduction procedure:** Trigger a primary acquisition exception simultaneously with a `closeTransport` or `recording` cleanup failure and run `AcquireCommand`.
* **Expected vs Actual behaviour:**
  * *Expected:* `stderr` reports each flattened inner exception message cleanly (without raw stack traces).
  * *Actual:* Only the generic wrapper message `"Acquisition failed and one or more cleanup operations also failed."` is written to `stderr`.
* **Consequences:** Harder operator diagnosis if both transport and cleanup fail during a USB disconnect/cancel fault.
* **Recommendation:** Handle `AggregateException` separately in `AcquireCommand.cs:191` and emit `string.Join("; ", agg.Flatten().InnerExceptions.Select(e => e.Message))`.
* **Dependencies:** None.
* **Acceptance criteria:** Unit test in `Adapters.Wire.Tests` / `AcquireCommand` confirming flattened inner error messages appear on `stderr`.
