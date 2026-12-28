# OVL-006H-B — Physical USB Synthetic Acquisition Readiness and Approval Checkpoint (Physical Experiment Blocked)

- **Status:** `OVL-006H-A` (PR #22), `OVL-006H-B` initial implementation (PR #23), and `OVL-006H-B` software acceptance (PR #24) are merged on `main` (`e1e963bd11b4c1be2b88b818410b981bd804af67`, CI run `48823844932` green: 193 ordinary .NET tests per OS, native C++ tests, Python oracles, and ESP32-S3 ESP-IDF v5.4.5 compilation). Gate `G0` is accepted strictly within its offline scope; physical gates `G1`–`G5` remain **unpassed**. **Physical port opening and flashing remain BLOCKED until the exact board/module/flash identity, backup/recovery procedure, and mandatory owner checkpoint below are explicitly confirmed.**
- **Preconditions:** `OVL-006H-A` merged (`espressif/idf:v5.4.5` ELF build green in CI; host-native `ovl_firmware_capture_tests` green).
- **Physical Safety Boundary:** USB-only isolated desk test. **No CAN transceiver**, **no TWAI peripheral initialization**, **no vehicle connection**, and **no external power/bus wiring**. Gate `G1`–`G5` remain unpassed unless explicitly reviewed separately.

## Software-Only Work Before the Owner Checkpoint

- Firmware starts idle and accepts one fixed, checksummed `OVL-SYNTHETIC-CONTROL-1` request for a fixed two-observation capture. Invalid requests do not start capture; a second valid request is rejected. The control contract is separate from device-to-host `OVL-WIRE-1`.
- `WireObservationSource` retains EOF completion by default and offers an explicitly selected terminal-message completion policy for persistent transports. Already-buffered trailing bytes fault the session. A timeout or cancellation is incomplete; cancellation and transport closure preserve an unknown tail.
- With terminal-message completion, trailing bytes are detectable only when they are already present in the same transport read as the terminal frame. Bytes that arrive later cannot be ruled out without another transport boundary or protocol contract; this implementation makes no claim to detect all future post-terminal bytes. Finite streams continue to use EOF completion.
- The CLI exposes an explicit `ovl acquire --port <COMn> --workspace <path>` command. It never opens a port at startup or chooses one automatically. It checks for stale buffered input and refuses without discarding it, starts the durable recorder before sending one binary trigger, uses a bounded 256-byte parser read buffer and a 30-second capture deadline, and closes the serial port via an idempotent transport closer (`IdempotentTransportCloser`) to unblock a pending Windows read on cancellation. It does not retry or reconnect.
- `AcquireCommand` owns the `SerialPort` and its `BaseStream`; `UsbSyntheticAcquisitionWorkflow` borrows the duplex stream and does not dispose it after a successful terminal capture. `ReadSignalingStream` initiates the underlying async read before signaling readiness (skipping readiness if the read faults or cancels immediately), and the workflow rechecks caller cancellation and recorder completion immediately before writing the trigger; this narrows the race window without claiming atomic coordination across independent transport and recorder state.
- Caller cancellation before read readiness (including while session creation or `MarkRecordingAsync` is pending) cancels the initial readiness wait immediately, closes the borrowed transport, waits up to the bounded cleanup deadline for the recorder task, and preserves both primary and secondary cleanup failures. If the recorder task outlives the bounded cleanup wait, a fault observer prevents unobserved task exceptions while the recorder retains ownership of its session lock until completion; a bounded caller wait does not prove that the underlying OS driver or hung store operation terminated.
- Host-side `SerialPort` ownership assumptions requiring physical verification on Windows: `SerialPort.Dispose()` is safe after idempotent guard, `BytesToRead` reflects stale input adequately, closing `SerialPort` unblocks an outstanding `BaseStream.ReadAsync` without leaking the handle, and driver buffering/USB packet fragmentation behave cleanly.
- Persisted evidence verification (`PersistedAcquisitionVerifier`) checks confirmed finalization, exact observation count (2), complete evidence with no unknown loss, `SyntheticDeclared` provenance (host-declared for controlled experiment, not cryptographic firmware authentication), single `device-monotonic` 1 MHz clock context, exact seed-1 raw bytes and sequences, decoded `V1` measurements, and matching SQLite inspection/replay summaries across distinct failure categories. It does not require one fixed evidence digest across boots.
- `fixtures/synthetic/wire-v1/firmware_capture_oracle.py` independently calculates the seed-1 SplitMix64 draws, raw bytes (`01 00 31 0B 00 00 00 00` -> `1432.5 rpm`; `02 00 C3 04 00 00 00 00` -> `81.9 degC`), and 240-byte reference session; the fixture is cross-checked against host-native firmware capture output and the software acquisition workflow in Windows and Ubuntu CI.
- Firmware logs main-task stack high-watermark and 8-bit heap free/minimum/largest-block values before and after capture to UART0. These are runtime readings; they have not been collected from the board.
- This host-native evidence does not prove physical USB behavior. No COM port has been opened and no firmware has been flashed.

## Firmware Artifact Verification (Software Evidence Only)

- **Current Accepted `main` Candidate (ONLY candidate for verified checkpoint):**
  - Source commit (`main`): `e1e963bd11b4c1be2b88b818410b981bd804af67` (PR #24 merge)
  - CI workflow run: `48823844932` (ESP-IDF `v5.4.5`, target `esp32s3`, software-only)
  - Artifact: `ovl-esp32s3-synthetic-e1e963bd11b4c1be2b88b818410b981bd804af67` (ID `16543328653`, size `1,688,177` bytes, expires `2027-01-10T16:24:03Z`)
  - Artifact ZIP SHA-256: `c5c9e023216418cba8d8a9ac74fdbf479cad20c2ac5b784e1c51bbeb452252d0`
  - Build configuration: `16 MB` flash, `DIO`, `80 MHz`, `0x31340` byte app (`201,416` byte `idf.py size`), static linker-map DIRAM `59,875 / 341,760` bytes and IRAM `16,383 / 16,384` bytes (linker-map categories, not measured runtime SRAM or full physical pool totals).
  - Image SHA-256 values and write offsets:
    - `0x0` `bootloader.bin`: `ad9ca189a9ae5e4ebea58d675331c835f166cff31b6cd79702a0d3d74196fdf5`
    - `0x8000` `partition-table.bin`: `7f00b6c042a89b15b0cac534f82ed988caf29278ff5700b0c511eb1b5bb7c820`
    - `0x10000` `ovl_esp32s3_synthetic.bin`: `1e08c7f2e71a77c6b806c45ee3b08cfc2efbee44b1350dce4cdf1ce34dc54c60`
- **Historical Artifacts (Superseded — Do Not Flash):**
  - Initial 2 MB builds from early `OVL-006H-B` development (wrong flash size configuration).
  - PR #23 merge artifact `ovl-esp32s3-synthetic-9bb741863bccd6283b159c0d6662cf85c75a0742` (ID `16517031372`, run `48771028398`).
  - PR #24 head artifact `ovl-esp32s3-synthetic-be97ae02aae01414907cc8e53394f2a22539122f` (ID `16524704735`, run `48789628613`).

## Read-Only Windows USB Enumeration & Hardware Checkpoint (BLOCKED — DO NOT FLASH)

Read-only Windows PnP enumeration (without opening any serial port) observed both physical USB endpoints when the cable was moved between connectors:
- **Native USB Serial/JTAG (`COM5`):** `USB Serial Device (COM5)` (`USB\VID_303A&PID_1001&MI_00`, Manufacturer: Microsoft) alongside `USB JTAG/serial debug unit` (`USB\VID_303A&PID_1001&MI_02`, WinUsb Device). This is the `OVL-WIRE-1` binary trigger/capture endpoint.
- **UART0 Bridge (`COM6`):** `USB-Enhanced-SERIAL CH343 (COM6)` (`USB\VID_1A86&PID_55D3`, Manufacturer: `wch.cn`). Connected to UART0 boot/diagnostic logs only; never use `COM6` as the `ovl acquire` binary endpoint.

### Mandatory Physical Approval Checkpoint (12 Items)
1. **Verified board and module identity:** **OUTSTANDING (BLOCKED).** Exact PCB manufacturer/revision, product listing or schematic, legible module shield marking (e.g., `N16R16` vs `N16R8`), physical flash capacity, and PSRAM configuration have not yet been confirmed. Firmware `16 MB / DIO / 80 MHz` is an unverified assumption until confirmed.
2. **Native USB connector and intended COM port:** Native USB-C connector confirmed via read-only PnP as `COM5` (`VID_303A&PID_1001&MI_00`).
3. **Separate UART diagnostic interface:** `COM6` (`VID_1A86&PID_55D3`, WCH CH343) identified as UART0 diagnostic console (optional second cable / read-only monitor).
4. **Verified firmware artifact:** `main` `e1e963bd` artifact `16543328653` (hashes listed above) — re-verify local extracted `.bin` SHA-256 values before flashing.
5. **Verified flash configuration:** Software build targets `esp32s3`, `DIO`, `80 MHz`, `16 MB` (`0x0`, `0x8000`, `0x10000`) — pending physical confirmation of actual flash chip size via read-only `esptool flash_id` (only after checkpoint approval).
6. **Backup and recovery plan:** Before writing flash, verify ROM download mode entry (`BOOT` + `RESET`), read flash ID, and back up existing flash regions (`esptool read_flash` to a local non-Git directory). Never run full-chip erase (`erase_flash`) or eFuse writes.
7. **Exact proposed commands (DO NOT RUN WITHOUT APPROVAL):**
   - Identify flash & back up (read-only): `python -m esptool --chip esp32s3 -p COM5 flash_id` and `python -m esptool --chip esp32s3 -p COM5 read_flash 0x0 <backup_size> <local_non_git_backup.bin>`
   - Flash candidate (no full-chip erase; overwrites bootloader/partition-table/app): `python -m esptool --chip esp32s3 -p COM5 -b 460800 --before default_reset --after hard_reset write_flash --flash_mode dio --flash_size 16MB --flash_freq 80m 0x0 bootloader.bin 0x8000 partition-table.bin 0x10000 ovl_esp32s3_synthetic.bin`
   - Acquire one-shot synthetic session: `ovl acquire --port COM5 --workspace <local_non_git_workspace> --session <session_id>`
8. **Expected idle startup:** Board boots idle; zero unsolicited `OVL-WIRE-1` frames emitted on `COM5`; boot/heap/stack logs appear on UART0 (`COM6`) only.
9. **One-shot trigger behaviour:** `ovl acquire` verifies `BytesToRead == 0`, starts SQLite recording before sending one 10-byte `OVL-SYNTHETIC-CONTROL-1` request, and does not auto-reconnect or re-arm.
10. **Expected two synthetic observations:** Observation 1 (`wire/ch/1`, `01 00 31 0B 00 00 00 00`, `1432.5 rpm`) and Observation 2 (`wire/ch/2`, `02 00 C3 04 00 00 00 00`, `81.9 degC`) followed by `DeviceStatus(TerminalComplete)`.
11. **SQLite inspection and replay checks:** `PersistedAcquisitionVerifier` + `ovl inspect` + `ovl replay` confirm `Finalized`, `StoppedNormally`, `Complete`, `SyntheticDeclared` provenance, `device-monotonic` 1 MHz clock, exact raw bytes, and 0 interpretation failures.
12. **Failure and recovery conditions:** Any flash-size mismatch, unexpected boot log on `COM5`, non-idle emission, incomplete/faulted capture, or `ovl acquire` failure stops the experiment immediately; capture remains diagnostic prefix only and board is restored from the local backup via ROM download mode (`BOOT` + `RESET`) if needed.

## Required Verification Steps (When Later Authorized)

1. **Exact Hardware & USB Identity Verification:**
   - Photograph/record the exact ESP32-S3 PCB silkscreen, revision, module marking, and flash/PSRAM chip ID (`esptool flash_id` — only when authorized).
   - Confirm data-capable USB cable on native USB Serial/JTAG (`COM5`) and optional UART0 monitor (`COM6`).
2. **Firmware Identity & Safe Idle Boot Verification:**
   - Verify boot console output over UART0 stays cleanly isolated from USB Serial/JTAG binary transport (no ROM/ESP-IDF log contamination inside `OVL-WIRE-1` COBS stream).
   - Verify power-on / reset leaves capture `Idle` (zero unsolicited frames emitted until explicit operator authorization).
3. **One-Shot Controlled Capture & Physical Termination (No Auto-Re-Arm):**
   - Trigger exactly one bounded synthetic acquisition via `ovl acquire --port COM5` and record host capture through `OpenVehicleLab.Adapters.Wire`.
   - Verify a subsequent request or USB reconnect does **not** silently re-arm or resume acquisition.
4. **Logical Completion Without Requiring Physical EOF:**
   - Verify `DeviceStatus(TerminalComplete)` cleanly ends logical acquisition while the physical USB port remains open, without blocking forever for OS EOF or using arbitrary timeouts as completion proof.
5. **Partial Reads, Disconnect & Resource Bounds:**
   - Verify fragmented host serial reads, clean `Stop`/cancellation, forced USB cable unplug mid-capture (confirming durable `UnknownTail` + preserved prefix in SQLite and safe host port cleanup without leaked handles), actual USB throughput, and runtime ESP32 FreeRTOS stack high-watermark measurements (`uxTaskGetStackHighWaterMark`).
