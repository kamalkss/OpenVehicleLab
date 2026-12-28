# Open-Source Ecosystem Investigation & Interoperability Backlog

- **Inspection Date:** 2026-12-10
- **Scope & Honesty Note:** Selected directories, top-level metadata, build manifests, and license notices were inspected via GitHub API on the exact default-branch commits below. This is a targeted engineering survey — **not** an exhaustive audit of every file in each repository, and **no third-party source code was copied into OpenVehicleLab**.
- **License Policy Guardrail:** Public visibility does **not** grant permissive reuse. Every production dependency or code reuse candidate requires an explicit owner license review (`MIT` / `Apache-2.0` preferred; `GPL` / `LGPL` / `MPL-2.0` / mixed trees isolated by format/process boundary; non-commercial `CC BY-NC-SA 4.0` rejected).

---

## 1. Inspected Repositories (15 Projects)

### Automotive Communication
1. **`collin80/SavvyCAN`** · Branch `QT6WIP` · Commit `39045e315d5993e406ddfce0295182cb221c87f9` · License: `MIT`
   - **Inspected Areas:** `bus_protocols`, `connections`, `dbc`, `docs`, root layout.
   - **Capabilities & Patterns:** Qt/C++ cross-platform CAN reverse-engineering UI supporting GVRET, SLCAN, SocketCAN, Lawicel, and DBC/KCD playback, graphing, and fuzz/flow views. Clean separation between connection adapters and DBC signal decoding.
   - **Limitations / Relevance:** Heavy Qt desktop coupling; cannot be embedded in Core. Immediate relevance: reference for DBC bit/endianness edge cases and GVRET/candump capture interop. **Classification:** `Learn from architecture` / `Support interoperable file formats`.

2. **`hardbyte/python-can`** · Branch `main` · Commit `1f08ea7cd8a2067ff8cb227e419963c556643e44` · License: `LGPL-3.0`
   - **Inspected Areas:** `can`, `test`, `doc` layout.
   - **Capabilities & Patterns:** Modular Python `BusABC` abstraction over SocketCAN, PCAN, Kvaser, SLCAN, Vector, USBtin, plus built-in `ASC`, `BLF`, `CSV`, `SQLite`, and `TRC` log readers/writers. Clean separation of transport interface from log format writers.
   - **Limitations / Licensing:** `LGPL-3.0` prevents direct static copying into closed or MIT-only libraries without LGPL obligations; best used externally in Python test tools/importers. **Classification:** `Use as an independent test oracle` / `Support interoperable file formats`.

3. **`cantools/cantools`** · Branch `master` · Commit `86d8f9d61b94c08a523188fdd9689601ff58de70` · License: `MIT`
   - **Inspected Areas:** `src`, `tests`, `docs` layout.
   - **Capabilities & Patterns:** Mature MIT-licensed DBC, KCD, SYM, ARXML, and CDD parser/encoder with integer/fixed-point/float signal packing, multiplexing, value tables, and `C` codegen.
   - **Limitations / Relevance:** Python-only library; cannot run directly inside .NET `Core` without IPC or a clean C# port. High value as an **independent oracle** for future Track B signal definition decoders. **Classification:** `Use as an independent test oracle` / `Consider a dependency after review` (external Python tooling).

4. **`linux-can/can-utils`** · Branch `master` · Commit `8425c5389c588419ffe68ff649e9ad5d4c966479` · License: Mixed (`LICENSES/GPL-2.0-only.txt`, `LICENSES/BSD-3-Clause`, `Linux-syscall-note.txt`)
   - **Inspected Areas:** `LICENSES`, `calc-bit-timing`, `include`, `cmake`, root tools.
   - **Capabilities & Patterns:** Canonical Linux SocketCAN C tools (`candump`, `cansend`, `canplayer`, `isotpdump`, `slcan_attach`). `candump` text log format (`(timestamp) interface ID#DATA`) is the de facto portable Linux CAN trace interchange format.
   - **Limitations / Licensing:** Mixed GPL-2.0 / BSD-3-Clause C utilities tied to Linux `AF_CAN` sockets. Must **not** copy GPL-2.0 C code into OVL; instead support the documented `candump` text log format independently. **Classification:** `Support interoperable file formats` / `Evaluate as an optional external tool`.

5. **`brendan-w/python-OBD`** · Branch `master` · Commit `a378bdd81d58c67d08050e4244173a9a7dbda73d` · License: `GPL-2.0`
   - **Inspected Areas:** `obd`, `tests`, `docs`.
   - **Capabilities & Patterns:** Classic Python SAE J1979 Mode 01/02/03/04/09 PID decoder over ELM327 serial/AT protocol with command registry, unit conversion (`pint`), and async watcher loop.
   - **Limitations / Licensing:** **`GPL-2.0`** prevents incorporation into permissive MIT/Apache libraries; additionally couples physical ELM327 serial parsing with PID tables and lacks raw-frame/quality separation. **Classification:** `Learn from architecture` / `Reject` (as direct code dependency due to GPL-2.0).

6. **`pylessard/python-can-isotp`** · Branch `v2.x` · Commit `6ee0355039ca119425a71562094cea5f2f3672c2` · License: `MIT`
   - **Inspected Areas:** `isotp`, `test`, `doc`.
   - **Capabilities & Patterns:** Clean MIT implementation of ISO 15765-2 transport protocol (SF/FF/CF/FC state machine, BS/STmin flow control, addressing modes, Linux SocketCAN `can-isotp` socket binding + software stack).
   - **Limitations / Relevance:** Strong architectural pattern for future offline/bench ISO-TP reassembly of raw multi-frame UDS captures in Python or C#. **Classification:** `Learn from architecture` / `Use as an independent test oracle`.

7. **`pylessard/python-udsoncan`** · Branch `master` · Commit `07d7be1fcfd17e41af9a30f1c5573774e45bcdbd` · License: `MIT`
   - **Inspected Areas:** `udsoncan`, `test`, `doc`.
   - **Capabilities & Patterns:** MIT ISO 14229 UDS service codecs (`ReadDataByIdentifier 0x22`, `ReadDTCInformation 0x19`, negative response `0x7F` subcodes) cleanly decoupled from transport connections (`BaseConnection`).
   - **Limitations / Relevance:** Good design reference for strict read-only DID codec tables vs raw UDS response persistence. Any write/routine/security services remain explicit non-goals in OVL. **Classification:** `Learn from architecture` / `Defer` (for post-G3 read-only DIDs).

### Automotive Platforms & Embedded Engineering
8. **`commaai/opendbc`** · Branch `master` · Commit `3846073c45e548167ffb62d1a85b8f4932c5966a` · License: `MIT`
   - **Inspected Areas:** `opendbc`, `docs`, `examples`.
   - **Capabilities & Patterns:** Large community-maintained MIT repository of vehicle DBC files + Python/C++ CAN parser/packer (`can/packer`, `can/parser`) with strict counter/checksum helpers and CI validation of signal bit layouts.
   - **Limitations / Relevance:** Community DBC accuracy varies per MY/trim/market; exact applicability must always be verified before attributing safety or mechanical truth. **Classification:** `Support interoperable file formats` / `Defer` (until Track B DBC support).

9. **`commaai/panda`** · Branch `master` · Commit `2ac5253ddb7f7533b7f082796cb7016ef71fdd1e` · License: `MIT`
   - **Inspected Areas:** `board`, `python`, `tests`, `examples`.
   - **Capabilities & Patterns:** Reference STM32/ESP-companion CAN-FD USB dongle firmware and Python host library; explicit hardware safety model (`safety_*.h` per-car TX allowlists, read-only default `SAFETY_SILENT`, CAN error counter & ring-buffer overflow reporting, binary USB bulk packets).
   - **Limitations / Relevance:** Directly reinforces OpenVehicleLab's safety architecture: silent/passive default, explicit queue-overflow counters rather than silent drops, and clean USB packet framing. **Classification:** `Learn from architecture` / `Independently implement a narrowly scoped capability`.

10. **`openvehicles/Open-Vehicle-Monitoring-System-3`** · Branch `master` · Commit `0d4f8b941f2ac6346b23a9c704b12faff82053dd` · License: `NOASSERTION` at GitHub API summary (`LICENSE` present at repo root; core OVMS v3 historically MIT with mixed third-party BSD/GPL/Apache components in tree — verify per-component headers before any reuse).
    - **Inspected Areas:** `vehicle`, `client`, `plugins`, `docs`.
    - **Capabilities & Patterns:** ESP32 / ESP-IDF production automotive telemetry firmware supporting modular `OvmsVehicle` adapters, CAN bus drivers, DBC metrics, and FreeRTOS task isolation.
    - **Limitations / Licensing:** Mixed third-party licensing and broad network/remote-control feature surface (cellular, MQTT, keyless/HVAC actuation) outside OVL's offline/passive safety scope. **Classification:** `Learn from architecture` (ESP-IDF C++ component patterns only) / `Defer`.

11. **`rusefi/rusefi`** · Branch `master` · Commit `8297b8418b4b4055e61523749de2cb3d489ade3c` · License: Mixed (`NOASSERTION` at GitHub API summary; `license.txt` at repo root; core ECU firmware GPL-3.0 with third-party subtrees).
    - **Inspected Areas:** `bin`, `.github`, top layout (engine control + TunerStudio INI / high-rate logging).
    - **Capabilities & Patterns:** Full open-source embedded ECU firmware with high-frequency trigger/crank/cam tooth logging, unit-tested host simulators (`simulator`), and explicit CI static/cross-build matrix.
    - **Limitations / Licensing:** GPL-3.0 ECU actuation code is completely outside OVL's scope; however, separating host-native unit-testable engine/capture logic from RTOS/MCU HAL (`firmware/app/capture` vs `firmware/esp32s3_synthetic`) follows the same sound embedded CI pattern. **Classification:** `Learn from architecture`.

12. **`espressif/esp-idf`** · Branch `master` · Commit `2ef4b3a9efb42740056f535aa2ff3312f8434c38` · License: `Apache-2.0` (with ESP-IDF component-specific notices)
    - **Inspected Areas:** `components`, `examples`, `tools`, GitHub release tags (`v5.4.5` published 2026-11-27, LTS-series stable release).
    - **Capabilities & Patterns:** Official ESP32-S3 SDK providing CMake component builds (`idf_component_register`), hardware `esp_timer_get_time()` monotonic microsecond SYSTIMER clock, `esp_random()`, UART console separation, TinyUSB (`esp_tinyusb`), and native fixed-function `driver/usb_serial_jtag.h`.
    - **Relevance:** Immediate pinned target toolchain (`espressif/idf:v5.4.5`) for `OVL-006H-A`. **Classification:** `Consider a dependency after review` (already selected as pinned target SDK for firmware ELF compilation).

### Visualization, Storage & Simulation
13. **`PlotJuggler/PlotJuggler`** · Branch `main` · Commit `96b58eb1617392b4a959553870b2a9cfc40b506` · License: `MPL-2.0`
    - **Inspected Areas:** `pj_app`, `docs`, `3rdparty`.
    - **Capabilities & Patterns:** High-performance C++/Qt time-series visualizer supporting `CSV`, `MCAP`, `ULog`, `DataLoaders`, monotonic timestamps, gap-preserving plotting, and synchronized zoom across heterogeneous channels.
    - **Limitations / Licensing:** `MPL-2.0` copyleft at file level for modifications; external CSV/MCAP export lets OVL users visualize sessions immediately without building a heavy Qt C++ plotter. **Classification:** `Evaluate as an optional external tool` / `Support interoperable file formats` (OVL CSV export already works cleanly).

14. **`foxglove/mcap`** · Branch `main` · Commit `9207fbdd4630e3c0681c52ab8a223187a9084ce5` · License: `MIT`
    - **Inspected Areas:** `cpp`, `python`, `benchmarking`.
    - **Capabilities & Patterns:** MIT self-contained binary log container with indexed chunking, per-channel schemas, CRC checksums, and multi-language reference implementations (`cpp`, `python`, `rust`).
    - **Limitations / Relevance:** Good future candidate for high-frequency oscilloscope waveform blocks (`OVL-015`) or external interoperability, **without replacing SQLite** as OpenVehicleLab's primary indexed evidence store in v0.x. **Classification:** `Learn from architecture` / `Defer` (evaluate if `OVL-015` waveform block sizes justify sidecar/container storage).

15. **`Ircama/ELM327-emulator`** · Branch `master` · Commit `dd3b1d2b5965c80e6d1cb855cce8154f8ba95558` · License: **`CC BY-NC-SA 4.0`** (verified in `README.md` license badge)
    - **Inspected Areas:** `elm`, `obd_dictionary`, `README.md`.
    - **Capabilities & Patterns:** Python ELM327 AT-command + ISO-TP + OBD-II scenario emulator supporting P1–P4 timing and SLCAN queries.
    - **Licensing Conflict:** **`CC BY-NC-SA 4.0` (NonCommercial + ShareAlike)** is incompatible with general open-source software distribution (MIT/Apache-2.0) and commercial workshop use. **Classification:** `Reject` as a code or bundled dependency (only permissive offline protocol specs or clean-room synthetic tests may be used in OVL).

16. **`barracuda-fsh/pyobd`** · Branch `main` · Commit `bf3b6d2b5965c80e6d1cb855cce8154f8ba95558` · License: **`GPL-2.0`**
    - **Inspected Areas:** `COPYING`, `obd2_codes.py`, `obd_sensors.py`, `obd_io.py`, `pyobd.py`, top-level `obd` layout.
    - **Capabilities & Patterns:** Python desktop ELM327 OBD-II reader combining wxPython UI, serial port I/O, PID sensor decoding (`obd_sensors.py`), and static DTC dictionaries (`obd2_codes.py`).
    - **Limitations / Licensing:** **`GPL-2.0`** prohibits incorporating code or bundled DTC tables into MIT/Apache-2.0 OpenVehicleLab libraries. Coupling of serial transport, UI, and scaling formulas also conflicts with OVL's raw-evidence separation. **Classification:** `Reject` (for code/data reuse due to `GPL-2.0`; independent reference check of standard J1979 math only).

---

## 2. Diagnostic Standards & Authoritative Source Strategy

| Source Category | Authority | Market | Vehicle Applicability | Access Restrictions | Redistribution Rights | Documented Access Method | Update Policy | Limitations |
|---|---|---|---|---|---|---|---|---|
| **OEM Repair Documentation** (e.g., Lexus/Toyota TechDoc EU vs North America TIS) | Vehicle manufacturer | Regional (EU/UK vs NA/JP) | Exact VIN/MY/engine/market (`4GR-FSE` UK 2011 IS250 != US IS250) | Paid subscription / per-VIN access | Strictly prohibited (copyrighted; keep local, never commit) | Authorized web portal (`lexus-tech.eu` for EU/UK) | Per OEM revision | Never assume US manuals/pinouts match UK RHD vehicles |
| **Manufacturer TSBs** | Vehicle manufacturer | Market-specific | Specific VIN/chassis range & symptom | OEM portal or national regulator filings | Do not redistribute copyrighted OEM text/diagrams | OEM portal or regulator summary feeds | Periodic OEM bulletins | Must verify exact market/engine/calibration applicability |
| **SAE & ISO Diagnostic Standards** (SAE J1979, J2012; ISO 14229, 15765-2, 11898) | SAE International / ISO | International | Generic OBD-II / UDS / CAN framing | Paid standard documents | Never bulk-import copyrighted standards tables | Licensed standards purchase | Edition revisions | Standards define generic frames/PIDs, not OEM-specific DIDs |
| **UK DVSA Recalls** | UK Government (DVSA) | United Kingdom | UK-registered makes/models/VIN ranges | Public UK Open Government / portal | Attributable public summaries per OGL terms | Official DVSA recall check service | Continuous | Safety recalls only; not general diagnostic procedures |
| **NHTSA Recalls & Manufacturer Communications** | US DOT / NHTSA | **North America (US)** | **US-market MY/models only** | Public dataset | Public US government data | Official NHTSA Web API / flat datasets | Daily/periodic | **Never assume US NHTSA TSBs/recalls apply unmodified to UK vehicles** |
| **Automotive Engineering References** | Technical publishers (Bosch, SAE papers) | International | Physical principles (thermodynamics, combustion, circuits) | Copyrighted books/papers | Cite primary source & original summary only | Print/licensed digital reference | Edition-based | Theory/principles only, not car-specific pinouts |
| **Specialist Instrument Docs** (PicoScope, DMM, pressure gauges) | Instrument manufacturer | International | Measurement hardware limits & probe scaling | Public manuals | Cite & link; do not redistribute | Manufacturer support downloads | Firmware/model updates | Instrument accuracy depends on probe calibration & setup |

---

## 3. Prioritized Interoperability Backlog (Section 11)

| Priority | Backlog Item | Target Track / Milestone | Strategy & Rationale |
|---:|---|---|---|
| **P1** | **ESP32-S3 Host-Testable Capture & Target Build (`OVL-006H-A`)** | Track C (Current) | Reuse portable `OVL-WIRE-1` + `espressif/esp-idf:v5.4.5` (`USB Serial/JTAG` + UART console isolation) without touching physical hardware yet. |
| **P2** | **`candump` Log File Importer** | Track B (`v0.2`) | Independently parse documented ASCII `(ts) iface ID#DATA` trace files (`linux-can/can-utils` interop) into immutable `RawBytes` evidence with `AcquisitionMethod.FileImport`. Zero GPL code copied. |
| **P3** | **DBC Versioned Signal Definitions & `cantools` Oracle** | Track B (`v0.2`) | Implement a small clean-room MIT/Apache DBC signal-unpacker verified in CI against `cantools` (`MIT`), keeping signal definitions versioned & hashed inside `Interpretation` digests (never mutating raw evidence). |
| **P4** | **PlotJuggler-Friendly Multi-Rate CSV / Session Export (`diff`)** | Track A (`v0.2`) | Extend existing CSV manifest + export to preserve sparse sample gaps (`Missing`/`Unsupported`) cleanly for PlotJuggler external visualization and add semantic `diff` across before/after captures. |
| **P5** | **Repeatable Diagnostic Case Packages & Reference Tool Comparisons** | Track A/B (`v0.2+`) | Bundle exported read-only SQLite snapshot + manifest + redacted manual notes + evidence/interp digests for reproducible peer/workshop review. |
| **P6** | **Virtual CAN / ECU Simulation & Read-Only ISO-TP/UDS Decoders** | Track B/C (`G1+`) | Clean-room ISO 15765-2 / read-only UDS (`0x22`, `0x19`) offline reassembly & test harness informed by `python-can-isotp` and `python-udsoncan` (`MIT`). |
| **P7** | **Oscilloscope Waveform Importer & High-Rate Block Evaluation** | Track B (`OVL-015`) | Evaluate actual sample-rate/chunk sizes before selecting SQLite BLOB chunks vs MIT `MCAP` sidecar containers for external crank/cam/voltage waveforms. |
