# Research Notes: Vehicle-Specific Definitions, Enhanced Diagnostics, and Guided Investigations

> **Scope & Licensing Reminder:** OpenVehicleLab does **not** redistribute copyrighted OEM repair manuals, SAE/ISO standards tables, or CC BY-SA 4.0 datasets unless an explicit licensing decision is recorded. External repositories and commercial tools were studied only for format lessons, protocol semantics, and workflow design.

---

## 1. OBDb Lexus-IS Research

- **Repository:** `https://github.com/OBDb/Lexus-IS`
- **Inspected commit:** `ebde9bf8863ef851a322b91a81e054f25c45b65d`
- **Key structure observed:**
  - `generations.yaml`: Separates generation cohorts (`XE10`, `XE20`, `XE30`, `XE40`) and model-year intervals rather than treating all "Lexus IS" vehicles identically.
  - `signalsets/v3/default.json` and `tests/test_cases/2009/`..`2013/`: Signal definitions bind CAN arbitration/ECU headers, request command bytes, response matching, bit offsets/lengths (`bix`/`len`), scaling/offset/unit (`mul`, `div`, `add`, `unit`), and per-year regression payloads (`test_cases`).
- **License & Redistribution:** Published under **CC BY-SA 4.0**; maintainers additionally request notice before shipping products that bundle OBDb definitions. Therefore, OpenVehicleLab **does not bundle or redistribute OBDb JSON files** in the repository.
- **Reference Vehicle Constraint (UK 2011 Lexus IS250, XE20, 4GR-FSE):** Even within XE20 (2006–2013), regional market differences (UK/EU vs USDM/JDM emissions calibrations), transmission variants, and model-year ECU hardware revisions alter supported UDS/KWP/CAN services and enhanced PIDs/DIDs. Local vehicle definition evaluation must classify candidate profiles as **`CandidateApplicable`** or **`InsufficientVehicleInfo`** unless verified against the exact vehicle/ECU calibration — never silently verified.

---

## 2. Open-Source Diagnostic Format & Protocol Lessons

| Reference Project | Area Studied | Key Design Lesson Applied | Reuse Decision |
|---|---|---|---|
| **OBDb (`OBDb/Lexus-IS`)** | `generations.yaml`, `signalsets/v3/default.json`, `tests/test_cases/*` | Declarative signals paired with concrete request/response hex regression vectors catch byte-order and scaling bugs early. Applicability must check year, generation, engine, market, and ECU. | Pattern reused independently; data **not** copied (CC BY-SA 4.0). |
| **python-udsoncan (`pylessard/python-udsoncan`)** | ISO 14229-1 UDS services (`0x19` ReadDTCInformation, `0x22` ReadDataByIdentifier), `Dtc.Status`, `DataIdentifier` codecs | UDS `0x19 02` / `0x19 0A` responses carry a `statusAvailabilityMask` declaring which bits in each DTC's 1-byte status are actually meaningful on that ECU; 3-byte DTCs preserve `HB-MB-LB` identity plus optional failure-type byte without assuming 2-byte OBD mapping when unknown. | Concepts applied cleanly in pure C# (`UdsEnhancedDecoder`). |
| **OBDWorkBench (`IcarusOffroad/OBDWorkBench`)** | Offline Windows diagnostic workbench & replay organization | Keeping replay, raw request/response logs, and OEM/custom parameter definitions separated avoids coupling transport byte logs to evolving scaling tables. | Independent C#/.NET Core + SQLite separation preserved. |
| **odxtools (`mercedes-benz/odxtools`)** & **cantools (`cantools/cantools`)** | Bit/byte extraction, endianness, signedness, scaling/offset, strict length/range validation | Reject malformed/truncated responses, validate bit/byte offsets against minimum payload length before decoding, and detect arithmetic overflow across raw ranges (`[min..max]`) at definition load time. | Small validated JSON schema (`ovl.vehicle-def.v1`), explicitly not an ODX or DBC clone. |

---

## 3. Guided Diagnostic Workflow Lessons (Bosch ESI[tronic], Snap-on Fast-Track, PicoScope Guided Tests)

- **Filter to fault-relevant evidence without hiding uncertainty:** Snap-on Fast-Track and Bosch ESI[tronic] surface sensors/actual values specifically related to the active fault family instead of dumping unrelated PIDs.
- **Separate "Back Door" ECU values from "Front Door" measurements:** Both Snap-on and PicoScope emphasize that OBD/UDS values reflect ECU-filtered inputs after ADC/threshold processing. Fault workflows must list required **external mechanical/electrical/oscilloscope checks** (e.g., manual fuel pressure gauge, voltage drop test, cam/crank scope waveform) alongside scan data.
- **Compete hypotheses — never swap parts from a code alone:** P-codes and 3-byte manufacturer codes indicate a *detection criterion*, not a failed component. Guided investigations track explicit hypothesis states (`Supported`, `Contradicted`, `Unresolved`, `NotAssessed`) tied to observed and missing evidence, deliberately omitting invented numeric confidence percentages.
