# OpenVehicleLab

OpenVehicleLab is a local-first automotive diagnostic evidence platform: **a vehicle diagnostic flight recorder that records honestly, replays reproducibly and allows evidence to be reinterpreted without destroying original observations.**

**Status:** Product v0.1 (`OVL-001`–`OVL-005-R`, Gate `G0` offline accepted), `OVL-006` (`OVL-WIRE-1`), `OVL-006B` / `OVL-006B-R`, `OVL-006H-A`/`B` (software-ready), `OVL-D01` (PR #26), `OVL-D02` (PR #27), `OpenVehicleLab.Desktop` (PR #28–#33), `OVL-S1` (PR #34), and **Batch 02** (`OVL-S1` verification reconciliation + `V1` fix, `OVL-S3`, `OVL-D1`–`OVL-D5`, `F-A1`, comprehensive audit; PR #35, merge commit `e5af2ae`) are merged on `main` (adds `OpenVehicleLab.Desktop.Tests` NUnit STA WPF verification, cross-process locked JSON stores, and hardened Desktop truthfulness, lifecycle, freshness, session identity, and error recovery). Batch 03A (PR #37, partial), Batch 03B (PR #38–#41) and later work up to PR #106, including the car reader, the Bluetooth adapter route, the desktop redesign, the read-only MCP server, the connect wizard, check-up, sensor cards, guided tests and report export, are also merged. No real-car test is recorded as passing any gate. Physical CAN TX, vehicle connections, and automotive safety gates (`G1`–`G5`) remain **unpassed**.

See [Supported Standardized OBD-II PIDs](docs/reference/SUPPORTED_PIDS.md) for verified PID coverage, precision, and limitations.

## Sensor monitor (Windows)

Switch to the **Expert view**. Choose **OBD demo** for a synthetic recording or open an existing local session. In **Monitor**, find a channel by signal or ECU, choose a clock segment and press **Play samples**. Use the arrow keys on the slider to step through evidence. The pace controls display speed only. Each segment shows up to the latest 500 indexed readings in the loaded analysis window.

Use **Inspect history** to select the same record in **Sensors**, then **Raw response** for an available ECU envelope or **Replay sample** to return. CSV rows have no raw ECU response. Freeze frames stay in Sensors. **Fault Codes** lists related signals and investigation notes. No physical vehicle connection is available.

Switch **Monitor mode** to **Simulator** to connect the offline scripted ELM/STN adapter (`ElmAcquisitionSession` + `ElmOperationPolicy` read-only allowlist), inspect capability discovery, record synthetic responses directly to SQLite (`ovl.obd.raw.v1`), watch rolling observations/age/stale transitions, and open the finalized capture across Replay, Fault Codes, and Evidence & quality. **Physical live** remains locked until hardware safety gates (`G1`–`G5`) pass.

Run the Windows synthetic UI check with `dotnet run --file tests/DesktopReplaySmoke.cs -c Release`. It writes previews to a unique temporary folder.

## Car version (Windows)

**Car owners:** download the setup program and follow [Set up OpenVehicleLab](docs/setup/INSTALL.md) ([فارسی](docs/setup/INSTALL.fa.md)). It needs nothing else. No release is published yet; see [Making a release](docs/release/RELEASING.md).

**Developers:** double-click `Install car app.cmd` once, and again after an update. It builds the car version, puts **OpenVehicleLab Car** on the Desktop and in the Start menu, and keeps the previous version. It needs the .NET 10 SDK. **Installing it approves nothing:** the first test on a real car needs the owner's yes. See the [first-test card](docs/agents/FIRST_TEST_CARD.md) and [SAFETY.md](docs/SAFETY.md).

## Vehicle-Specific Definitions, Enhanced UDS & Guided Investigations

`OpenVehicleLab.Desktop` supports offline vehicle-specific read-only definition packs, synthetic/offline UDS decoding, and guided fault investigations:

- **Local Vehicle Definition JSON (`ovl.vehicle-def.v1` or `v2`):** Load via **Vehicle Info → Load Definition JSON...** (or test with **Enhanced Demo**). Validated for required fields, duplicate/overlapping layouts, bit/byte bounds, numeric scaling overflow, supported units, and independent `expectedExamples`. Incompatible or insufficiently identified vehicles are blocked from decoding authoritative sensor measurements.
- **Enhanced Offline UDS Decoding (`ovl.uds.raw.v1`):** Read-only decoding for Service `0x19` (`0x02` / `0x0A`, preserving raw 3-byte codes and `statusAvailabilityMask` warnings without fabricating 5-character codes for unfamiliar payloads) and Service `0x22` DataIdentifiers when gated by an applicable definition pack. Existing `ovl.obd.raw.v1` recordings remain unchanged.
- **Guided Fault Investigations:** Inspect competing physical hypotheses, available/missing session measurements, and required external ("front-door") tests in **Fault Codes → Guided Investigation**, persisted locally in `%LOCALAPPDATA%\OpenVehicleLab\guided-investigations.json` without altering SQLite evidence.
- **Vehicle History, Reference Recordings & Two-Session Comparison:** Associate SQLite/CSV sessions with a `VehicleApplicabilityProfile`, designate `UserDesignated` reference recordings (`ColdStart`, `WarmIdle`, `BeforeRepair`, `AfterRepair`, etc.), log maintenance/repair events (`%LOCALAPPDATA%\OpenVehicleLab\vehicle-history.json`), inspect cross-session fault recurrence grouped strictly by `(Code, Namespace, ECU)`, apply selectable sample windows on large imports, and compare compatible signals across recordings with unweighted sample statistics and non-simultaneous relative-time overlays in **History & Compare**.
- **Licensing & Compatibility:** No OEM manuals or `OBDb` (`CC BY-SA 4.0`) definition datasets are bundled. UK 2011 Lexus IS250 (`4GR-FSE`) enhanced protocol compatibility remains unverified. Physical acquisition remains unexecuted pending [Practical Acquisition & Hardware Preflight](docs/research/PRACTICAL_ACQUISITION_AND_HARDWARE_PREFLIGHT.md) (`G1`–`G5` unpassed).

## Importing external CSV recordings (Windows Workbench)

Use **Import CSV...** in `OpenVehicleLab.Desktop` to inspect local CSV logs without modifying the original file:

- **Generic Wide CSV (`.csv`):** Timestamp column + one column per sensor (e.g., `SECONDS,Engine RPM (rpm),Coolant Temp (°C)`). Tested against synthetic multi-column fixtures; compatible with generic CSV exports from apps like Torque Pro and OBD Fusion when exported cleanly (vendor-specific multi-stream quirks remain unverified until tested on real user exports).
- **Car Scanner Long CSV (`.csv`):** `SECONDS;PID;VALUE;UNITS` layout (semicolon or comma delimited).
- **Evidence & Privacy Guarantees:** Imported files are hashed locally (`SHA-256`), persisted via SQLite as `ReportedSample` records with `FileImport` / `Unverified` provenance (never fabricating ECU CAN/OBD bytes), and kept strictly local without uploading files or VINs. Backwards timestamp discontinuities automatically open separate `ClockSegment`s instead of sorting away resets.

## Car files (Windows Workbench)

Explanations of fault codes and sensors are in JSON files, in [vehicle-profiles](vehicle-profiles/README.md). They are built into the app, the report, the command line and the AI server, so all four say the same. A recording that was read from one of the known cars chooses its car by itself; a desk test never does. **Vehicle Info** shows the car, and you can correct it there. The meaning of about 250 common codes comes from two public sources each, named in the fault details; causes and first checks are general hints of this project. For a sensor, select it on the **Sensors** page and open **What does this mean?**

**Open my car folder** makes `%USERPROFILE%\OpenVehicleLab-car-workspace\cars\<car>` with an empty `my-car.json` for your own notes and a `HOW-TO.txt` with an example. Your notes are shown below the built-in text as **Your own note**. They stay on your PC and are never in a report or an answer to an AI tool. A `limits.json` in the same folder (format `ovl.rule-thresholds.v1`, each limit with its source) is used for that car only; **Edit limits...** beside the rule findings writes it for you. If a file has a mistake, the app says what is wrong and does not use it.

## Start page, Simple and Expert view (Windows Workbench)

The app opens on **Start**: your car, its last reading with the fault codes it reported, and buttons to read the car (only in the car build), open the last check-up, open the car diary, export a report or try the demo. Nothing connects by itself, and a demo is never shown as your last reading.

The first start uses the **Simple view**: the pages Start, Check-up, Visual map, Wiki, Diary and Sensors, recording names such as "Lexus IS250, 24 Dec, 14:20", and no identifiers, folders or technical columns. **Expert view** at the top right shows every page and column. The choice is remembered. A link to a page that Simple does not have opens it in Expert, with a button to go back. Warnings are shown in both views: invented values, imported files, incomplete recordings, codes you typed in, and a connected car.

**Visual map** draws four systems of the car (air, fuel and cylinders; exhaust and catalysts; cooling; charging and modules) with what the open recording shows of each part: a fault or finding, borderline, observed, missing or not read. It is our own simplified drawing, not a wiring diagram, and no part is ever called healthy. **Wiki** searches guides written for this project, the cited fault codes and the sensor explanations, all on this PC.

In the Simple view, **Sensors** shows a card for each sensor, in the groups engine, fuel, temperature, electrical and other: the newest value, the lowest and highest, and a small graph. In the car build, the same cards show the age of each value while a car is being read. A sensor without a value says why. Cards have no colour for good or bad, because the app has no limit for them.

- **Star:** keeps a sensor at the top for this car. The choice is stored on this PC in `%LOCALAPPDATA%\OpenVehicleLab\sensor-favourites.json`, without values.
- **Search:** finds words in the name, and otherwise in the explanation.
- **Click a card:** a large graph and what the sensor means. **Show details** opens the technical table in the Expert view.
- **Compare:** two to four graphs with the same time scale, each with its own value scale. If the values are from different parts of a recording, the page says that the graphs do not line up.

## Car diary (Windows Workbench)

**Diary** is one timeline for each car: fuel, repairs, symptoms and notes that you write down, between the readings of that car, which appear by themselves.

- **Fuel:** write the date, mileage and litres at each fill-up. The fuel use in L/100 km and UK mpg is worked out from one full tank to the next, and does not depend on a sensor. Fill-ups in between are added up. If a fill-up is missing or the mileage goes backwards, the app shows no number and says why.
- **Before and after a repair:** opens the last reading from before that day beside the first one from after it, on the **History & Compare** page.
- **Save as table (CSV):** for a spreadsheet, without folders and session IDs.
- **Private:** the diary stays on this PC, in `%LOCALAPPDATA%\OpenVehicleLab\vehicle-history.json`. AI tools cannot read it. It is in an exported report, as `diary.csv`, only if you tick that on the Diary page. The tick is off at every start.
- **Room:** all cars together have 500 entries. Readings that appear by themselves do not count. The app warns when 50 places are left. A full diary refuses new entries, and nothing is ever deleted by itself.

## Guided tests (car build)

**What to do** offers two tests before the engine is started and six after **Record with engine running**. The car stays parked outdoors, in Park or neutral, with the handbrake on. A test reads only values that a normal reading also asks for.

| Test | You do | It shows |
|---|---|---|
| Warm-up from cold | Idle | Coolant temperature each minute, until 80 °C or 9 minutes |
| Fuel trim at two speeds | Idle, then about 2,500 rpm, 1 minute each | Fuel trims, airflow and load at both speeds |
| Charging | Lights and heated window off, on, off | Voltage at each step |
| Cold-soak sensor check (engine off) | Ignition on, 30 seconds | Temperature and pressure sensors side by side |
| Oxygen and A/F sensor snap-throttle | Idle, a short rise to about 2,500 rpm, idle | Commanded ratio and fuel trims |
| Idle vacuum and EVAP purge stability | Warm idle, 90 seconds | Manifold pressure, air flow, purge and vapour pressure |
| Hybrid battery load check | Ready mode: little load, much load, off | The car's own battery figure and voltage |
| Battery and alternator recovery (engine off) | Ignition on, then start and idle | Voltage before and after the start |

A test ends at once if the speed shows that the car moves. **Stop** works at every moment, and **I could not do this** ends a test. A test that was not done as described is **Inconclusive** and is not kept. A result shows what was measured, beside your earlier results for the same car. It never says that a value is high or low. Results are kept on this PC in `%LOCALAPPDATA%\OpenVehicleLab\guided-tests.json`, at most 200.

## Ask AI

**Ask AI** on the Start page connects Claude Code or Codex to your saved readings with one copied command. The assistant can only read; see [the server's notes](src/OpenVehicleLab.Mcp/README.md). What it reads goes to that AI provider.

## Exporting a report (Windows Workbench)

**Check-up** in the side menu puts one recording on one page, in plain words: faults and what to look at next, the warning light, values saved with a fault, self-tests, voltage, what the app noticed, and what was **not** checked. It opens by itself after a car reading. It never says that a car is healthy: an empty list only means that the answers held nothing. **Show details** opens the technical page. The HTML report starts with the same check-up.

Press **Export report** while a recording is open. The app writes a new folder with `report.html` (one offline page with fault codes, sensors and graphs; it can be printed), `readings.csv` (every analysed reading), `summary.txt` (the text of `ovl summary`) and, right after reading a car with the step-by-step wizard, `adapter.txt` (how fast and how well the adapter answered). VIN, calibration ID, adapter address, file paths, session ID and raw replies are left out. The report describes the recording only: codes typed by hand and loaded limits are not in it. The recording is not changed.

**Explicit non-claims:** OpenVehicleLab is not certified automotive equipment, not forensic-grade or tamper-proof instrumentation, not a replacement for manufacturer diagnostic equipment, not a validated vehicle diagnostic product, and not roadworthy equipment. No OEM affiliation is claimed. **License:** free for noncommercial use under [PolyForm Noncommercial 1.0.0](LICENSE.md); commercial use needs a [paid licence](COMMERCIAL.md). Source is available, but this is not an open source licence.

## Development quick start (Windows offline)

Requires a supported **.NET 10 SDK** matching [global.json](global.json) (`rollForward: latestPatch`, prerelease disabled). No vehicle, hardware, database, or cloud account is required.

```powershell
dotnet --version
dotnet restore OpenVehicleLab.slnx --locked-mode
dotnet build OpenVehicleLab.slnx -c Release --no-restore
dotnet test OpenVehicleLab.slnx -c Release --no-build

# Or both check tiers: everyday, then the full one (see docs/agents/TEST_AND_REVIEW.md)
pwsh -File tools/verify-all.ps1 -Fast
pwsh -File tools/verify-all.ps1

# Launch the Windows WPF Diagnostic Workbench (with an offline synthetic SQLite demo session)
dotnet run --project src/OpenVehicleLab.Desktop -c Release --no-build -- --demo

# CLI offline diagnostic recording and investigation
dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- simulate --scenario obd-diagnostic-demo --workspace C:\Temp\ovl-demo --session diag-demo
dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- diagnose --workspace C:\Temp\ovl-demo --session diag-demo
dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- inspect --workspace C:\Temp\ovl-demo --session diag-demo
dotnet run --project src/OpenVehicleLab.Cli -c Release --no-build -- replay --workspace C:\Temp\ovl-demo --session diag-demo --digest --decoder v2
```

## Product objectives

### First software objective (Product v0.1 — offline, no hardware)
A user can generate a deterministic synthetic vehicle session, record it durably, inspect its completeness and declared gaps, replay it deterministically to a canonical evidence digest, and export its observations to CSV — requiring no vehicle, no ESP32, no cloud service and no external hardware.

### Proposed first practical vehicle investigation (owner-reviewable, gated)
Investigate and compare engine behaviour during **cold start, warm-up, and stable idle** on the owner's first target vehicle (Lexus IS250; exact model year, market, transmission, ECU calibration, DLC wiring and diagnostic coverage remain unverified). Candidate observations, subject to exact vehicle verification and applicable safety gates, include engine speed, coolant temperature, intake air temperature, supported fuel-trim observations, documented DTC information, and other supported operating-condition measurements. Later work may add documented misfire observations, verified VVT parameters, camshaft/crankshaft correlation, and imported oscilloscope measurements.

This investigation is a **proposed objective**, not a confirmed mechanical diagnosis and not an assumption that all listed signals are accessible on the target vehicle.

## Authoritative documentation

One authoritative home per concern (linked rather than duplicated):

- **Architecture:** [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)
- **Architecture decisions:** [ADR 0001 — Foundation](docs/adr/0001-foundation.md) (Accepted, offline scope) · [ADR 0002 — Offline Engine](docs/adr/0002-offline-engine.md) (Accepted, offline scope)
- **Contracts:** [Evidence & Storage](docs/contracts/EVIDENCE.md) · [Canonical Serialization & Replay](docs/contracts/CANONICAL.md) · [Wire Protocol (Deferred)](docs/contracts/WIRE.md)
- **Safety & Publication:** [Safety gates](docs/SAFETY.md) · [Publication & privacy policy](docs/PUBLICATION.md) · [Security reporting](SECURITY.md)
- **Delivery:** [Roadmap](docs/ROADMAP.md) · [Tasks (OVL-001–005 & future gates)](docs/tasks/OVL-002.md)
- **Contributing & Agents:** [Contributing](CONTRIBUTING.md) · [Agent contract](AGENTS.md) · [Agent start here](docs/agents/START_HERE.md) · [Test & review](docs/agents/TEST_AND_REVIEW.md) · [Risk register](docs/agents/RISK_REGISTER.md)
