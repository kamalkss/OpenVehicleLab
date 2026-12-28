# OVL-006H-A — ESP32-S3 Target Firmware and Open-Source Ecosystem Engineering

- **Status:** In implementation on `task/OVL-006H-A-esp32-target-firmware` (software-only; **zero hardware access**, Gates `G1`–`G5` unpassed).
- **Base commit:** `1e6f3894e5df609debf95d3f105813244c41a22c` (PR #19, PR #20, and PR #21 merged; main CI `48605614599` green on Ubuntu & Windows).
- **Objectives:**
  1. Document source-level open-source ecosystem findings, license boundaries ([docs/research/OPEN_SOURCE_ECOSYSTEM.md](../research/OPEN_SOURCE_ECOSYSTEM.md)), and the 25-capability product catalogue ([docs/product/CAPABILITY_CATALOGUE.md](../product/CAPABILITY_CATALOGUE.md)).
  2. Implement a small, clean, host-native-tested portable synthetic firmware capture module (`firmware/app/capture/`) linking the existing `firmware/protocol/` `ovl_wire` codec directly (zero duplication, zero ESP-IDF/RTOS coupling).
  3. Integrate a minimal, reproducible **ESP-IDF `v5.4.5`** `esp32s3` target application (`firmware/esp32s3_synthetic/`) reusing both `ovl_wire` and `firmware/app/capture/`, compiled and size-reported in dedicated Linux CI without requiring ESP-IDF for `.NET` builds.
  4. Prepare the non-authorized physical USB bench outline ([OVL-006H-B](OVL-006H-B.md)).

---

## 1. Board Inventory & Hardware Assumptions

| Category | Recorded Details |
|---|---|
| **Owner-reported hardware** | ESP32-S3 N16R16 development board; planned Adafruit CAN Pal 5708 transceiver for later isolated bench tests; CANable not assumed available. |
| **Manufacturer-verified ESP32-S3 SoC facts (Espressif docs)** | Dual-core Xtensa LX7, integrated USB Serial/JTAG hardware controller + USB OTG (TinyUSB-capable), 52-bit hardware SYSTIMER driving `esp_timer_get_time()` at `1 MHz` (`1 us` resolution), hardware TRNG `esp_random()`. |
| **Unverified assumptions** | Exact PCB manufacturer/revision, flash/PSRAM pin routing & octal vs quad mode configuration, dual USB-C port wiring (`USB` vs `UART` silkscreen), onboard RGB/LED/button GPIOs, and 3.3 V / 5 V power rail tolerances. |
| **Target decision** | Build against generic Espressif `CONFIG_IDF_TARGET="esp32s3"` (`espressif/idf:v5.4.5`) with **no guessed GPIO assignments** and **no N16R16 PSRAM reliance** (`sdkconfig.defaults` stays within internal SRAM defaults). **Not verified on the owner's physical PCB.** |

---

## 2. ESP-IDF & Toolchain Selection

| Component | Selection & Rationale |
|---|---|
| **SDK** | **ESP-IDF `v5.4.5`** (official `espressif/esp-idf` release tag `v5.4.5` published 2026-11-27, installed via `/tmp/esp-idf/install.sh esp32s3` on `ubuntu-latest` CI rather than pulling the ~14 GB multi-target Docker image). Chosen over `v6.x` newest branch for stability and conservative API surface. |
| **Host Native Toolchains** | Windows CI / local: MSVC 19.44 (`vcvars64`) + CMake `>= 3.16`; Ubuntu CI: GCC + CMake + `Debug` ASan/UBSan. Host builds run without ESP-IDF installed. |
| **Compiler Policy** | C++17 (`CMAKE_CXX_STANDARD 17`), warnings-as-errors (`/W4 /WX` MSVC; `-Wall -Wextra -Wpedantic -Werror` GCC/Clang), zero exceptions/RTTI in ESP-IDF (`CONFIG_COMPILER_CXX_EXCEPTIONS=n`, `CONFIG_COMPILER_CXX_RTTI=n`), zero dynamic allocation in `ovl_wire` and `ovl_firmware_capture`. |

---

## 3. Boot Identity, Monotonic Clock & Safe Startup

- **Boot Identity:** `Hello` and every frame header carry a nonzero `u64` `boot_id` (`esp_random()` combined across two 32-bit calls, mapping `0ULL` to `1ULL` if zero — never an authentication proof, strictly a per-boot execution-context identifier). On reset, a new `boot_id` starts. Firmware boots idle and requires one valid, explicit `OVL-SYNTHETIC-CONTROL-1` start request; boot-triggered capture configuration was removed in OVL-006H-B. The request gate rejects repeated requests for that boot, and `SyntheticCaptureSession::RunOnce` also rejects any repeated call with `CaptureStatus::AlreadyExecuted`.
- **Monotonic Clock:** `EspMonotonicClock` wraps `esp_timer_get_time()` (`TickFrequencyHz = 1_000_000`, `ResolutionTicks = 1`). Host-native tests inject a controlled `IMonotonicClock` verifying backward clock rejection (`ClockBackward`), read failure (`ClockFailure`), and `> Int64.MaxValue` range rejection (`ClockOverflow`). Physical oscillator drift and USB-to-host clock mapping uncertainty remain unmeasured until Gate `G1`+ / `OVL-006H-B`.

---

## 4. USB Transport Engineering Decision

| Candidate | Analysis | Decision |
|---|---|---|
| **USB Serial/JTAG** (`driver/usb_serial_jtag.h`) | Fixed-function ESP32-S3 hardware controller; lightweight `usb_serial_jtag_driver_install` (2 KiB TX/RX ring buffers), no external TinyUSB descriptors or background USB host stack needed, works with UART0 (`CONFIG_ESP_CONSOLE_UART_DEFAULT=y`) kept separate for bootloader/ROM/panic console logs so binary `OVL-WIRE-1` COBS frames stay clean. Requires checking physical USB port routing on the actual PCB and handling `usb_serial_jtag_write_bytes` partial writes and `tx == 0` stalls when no host reads. | **Selected** for `OVL-006H` target sink. |
| **TinyUSB CDC** (`espressif/esp_tinyusb`) | Flexible OTG stack supporting multiple CDC interfaces, but pulls in additional managed component dependencies, endpoint descriptor configuration, and a TinyUSB FreeRTOS task. | **Not selected** (higher complexity without demonstrated need). |
| **USB-to-UART Bridge** | Depends on board-specific external CP2102/CH343 wiring and shares UART0 with ROM/IDF boot logs unless moved to a different UART. | **Not selected** for binary transport; UART0 reserved for diagnostic/boot console text separation. |

---

## 5. Logical Capture Boundary Proposal (For Future Persistent Transport `OVL-006H-B`+)

In `OVL-006B` (finite synthetic streams), `WireObservationSource` requires `DeviceStatus(TerminalComplete)` followed by OS EOF (`CompleteStream == false`). Over a physical persistent USB connection, the port stays open after `TerminalComplete`:
- **Proposed `OVL-006H-B` boundary:** Treat **verified `DeviceStatus(TerminalComplete)`** (strict `EmittedObservations == received`, zero drops, zero parser errors, clean `0x00` frame boundary, zero post-terminal bytes buffered in the logical window) as completing one finite logical capture session **without requiring the physical OS port to close**; immediately detach the consumer without waiting for arbitrary timeouts to guess completion.
- If the USB port disconnects, errors, or closes **before** `DeviceStatus(TerminalComplete)`, report `SourceFailureKind::TransportInterruption` / `MissingTerminal` → durable `UnknownTail` + `Incomplete`. Any trailing bytes after `TerminalComplete` or new host capture triggers require an **explicitly authorized new source/session** (never auto-rearming or silently dropping bytes).

---

## 6. Bounded Buffer Ownership & Transport Accounting

- `ovl_wire` constants (verified): `MaxPayload = 512 B`, `MaxDecodedFrame = 548 B`, `MaxCobsEncoded = 551 B`, `MaxWireFrame = 552 B`.
- `SyntheticCaptureSession` uses one fixed 552-byte stack buffer per frame (`frames_written` encoded synchronously, zero retained observation queue).
- Partial writes advance a bounded slice loop with an explicit `max_zero_progress_retries` limit (`CaptureStatus::WriteStalled`), preventing infinite blocking when no host consumes USB data.
- `DeviceStatus(TerminalComplete)` is sent **only** when every preceding `Hello` and `SyntheticObservation` write succeeded completely without error or cancellation. A transport write success proves only local driver acceptance, never host receipt or SQLite commit.

---

## 7. Firmware Failure Modes & Effects Analysis (FMEA)

| Failure Mode | Detection | Effect | Prevention & Safe Stop | Host Evidence Available | Verification |
|---|---|---|---|---|---|
| 1. Invalid `CaptureConfig` | Precondition check (`boot_id == 0`, count overflow, retry=0) | No frames emitted | State stays `Faulted`/`InvalidConfig` | None / no capture started | Host unit test |
| 2. Boot ID generation zero/collision | Zero-guard on `esp_random()` pair | Rejected or OR-ed to valid nonzero `u64` | Guarantee `boot_id != 0`; never treat as auth | `Hello.boot_id` | Code review + unit test |
| 3. Clock failure / unavailable | `!clock.TryReadTicks(...)` | Stops before invalid timestamp | Safe abort (`ClockFailure`); no `TerminalComplete` | `UnknownTail` if partial | Host mock clock failure test |
| 4. Clock backward / `> Int64.MaxValue` | Monotonic check + `> INT64_MAX` guard | Violates `ClockTimestamp` monotonicity | Abort (`ClockBackward`/`ClockOverflow`), never wrap | Host rejects or `UnknownTail` | Host unit tests |
| 5. Protocol `EncodeWireFrame` failure | Status `!= WireStatus::Ok` | Frame cannot serialize | Safe abort (`EncodeFailure`); zero partial write | Prior prefix + `UnknownTail` | Host unit test |
| 6. Counter overflow (`u64` seq) | Overflow check before `obs_count + 2` | Wraparound corruption | Reject configs exceeding counter bounds | Config error before start | Config validation test |
| 7. USB ring-buffer exhaustion / stall | `usb_serial_jtag_write_bytes` returns `< len` repeatedly | Stalled stream without progress | Bounded `max_zero_progress_retries` → `WriteStalled` | Missing `TerminalComplete` → `UnknownTail` | Host zero-progress test |
| 8. Partial write across chunks | `written < remaining` | Truncated frame if abandoned | Loop remaining bytes until complete or stall/error | Incomplete frame caught by `TruncatedFrame` | Host 1B/7B partial sink test |
| 9. USB disconnect mid-capture | Write returns error / transport fault | Host stops receiving | Stop immediately (`WriteFailure`), never emit `TerminalComplete` | `TransportInterruption` / `UnknownTail` | Host `WriteFailure` test |
| 10. Unexpected device reset | MCU reboots; new `boot_id` | Active capture lost mid-stream | Default `Idle` on boot; a new explicit control request is required; no auto-rearm | Missing `TerminalComplete` / `boot_id` mismatch if reconnect | One-shot trigger gate tests + code inspection |
| 11. Boot/ROM console interference | Shared USB console corrupts binary stream | COBS/CRC framing errors on host | Route `CONFIG_ESP_CONSOLE_UART_DEFAULT=y` away from USB JTAG | `MalformedCobs` / `CrcMismatch` | `sdkconfig.defaults` + parser tests |
| 12. Missing terminal on fault | Any fault skips `DeviceStatus(TerminalComplete)` | Prevents false `Complete` capture | Only emit `TerminalComplete` on verified clean loop | `MissingTerminal` / `UnknownTail` | Host mid-stream fault test |
| 13. Repeated capture invocation | `state_ != CaptureState::Idle` | Duplicate/re-armed stream | Reject immediately (`AlreadyExecuted`) | Host rejects non-fresh session | Host repeated-`RunOnce` test |
| 14. Output sink error | `SinkWriteStatus::Error` or flush failure | Partial/lost tail frames | Transition to `Faulted`, abort immediately | Missing `TerminalComplete` → `UnknownTail` | Host sink-error test |
| 15. Incompatible host protocol version | Host decoder checks `major=1, minor=0` | Frames rejected (`UnsupportedVersion`) | Shared `ovl_wire` constants + golden fixtures | `ParserRejection` | Cross-language golden vector CI |
| 16. Stack exhaustion risk | Compiler static analysis + `8192 B` task stack | Stack overflow / guru meditation | Zero heap, single 552B frame buffer; runtime HWM pending `G1` | Device reboot / reset | `idf.py size` (runtime HWM deferred to `G1`) |
| 17. Watchdog / cooperative starvation | Long synchronous write loop | Task watchdog reset | Bounded per-write timeout (`100 ms`), bounded retries, yield in idle | Missing `TerminalComplete` / reboot | Physical bench check (`OVL-006H-B`) |
