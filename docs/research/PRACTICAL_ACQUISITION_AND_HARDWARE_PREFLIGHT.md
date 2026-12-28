# Practical Windows Read-Only Acquisition Recommendation & ESP32-S3 Preflight

> **Safety Gate Notice:** Physical gates `G1`–`G5` remain **UNPASSED**. Do not open COM ports, flash firmware, initialize CAN/TWAI, connect to a vehicle, or send OBD/UDS frames before explicit owner approval.

---

## 1. Practical Read-Only Windows Vehicle Acquisition Recommendation

Lessons reviewed from read-only open-source tooling (`python-OBD`, `IcarusOffroad/OBDWorkBench`, `pylessard/python-udsoncan`):

| Option | Protocols & Connection | Advantages | Limitations | Approval & Verification Needed |
|---|---|---|---|---|
| **STN / ELM327-compatible USB Adapter (e.g., OBDLink EX / SX USB-VCP)** *(Recommended initial Windows read-only route)* | ISO 15765-4 CAN, ISO 9141-2 / KWP2000; Windows Virtual COM Port (`SerialPort`) | Mature hardware CAN/KWP framing; zero firmware build needed for initial read-only PID/DTC polling; isolates raw bus timing cleanly. | Requires strict allow-listed read-only commands (`AT` setup + Modes `01/02/03/06/07/09/0A` only — block Mode `04` clear DTCs & non-read-only UDS); clone ELM327 v1.5/v2.1 often corrupt ISO-TP multi-frame (`ATCAF0`/`CF` bugs). | Owner confirmation of hardware model; bench OBD simulator verification comparing `AT` adapter captures against existing Python oracles. |
| **J2534 Pass-Thru (Windows DLL)** | SAE J2534-1 CAN / ISO-TP / K-Line | Direct multi-frame ISO-TP & OEM protocol support if needed later for UDS/Toyota KWP/CAN. | Higher driver variance across interfaces; unnecessary complexity until verified enhanced vehicle access is required. | Future milestone (`G3`/`G4`). |
| **ESP32-S3 Custom Acquisition Bridge (`OVL-006H` / `OVL-WIRE-1`)** | Native USB Serial/JTAG (`OVL-WIRE-1` COBS + CRC-32C) | Deterministic timestamps (`ClockSegment`), raw frame fidelity, lossless framing. | Requires physical board/flash verification, transceiver (`G1`/`G2`), and firmware acceptance. | Separate OVL-006H-B owner hardware checkpoint below. |

### Safest Implementation Boundary (Future Task)
- Reuse `IObservationSource` -> `RecordingCoordinator` -> `SqliteSessionStore` so read-only live acquisitions produce immutable `ovl.obd.raw.v1` / `ovl.uds.raw.v1` records with explicit `AcquisitionMethod` and `ProvenanceVerification`.
- Enforce an explicit read-only AT/request allowlist (forbidding Mode `0x04` Clear DTCs, Mode `0x08`, UDS `0x10` extended session programming, `0x27` security access, `0x2E`/`0x2F`/`0x31` write/control services).

---

## 2. Updated ESP32-S3 Hardware Preflight (OVL-006H-B)

### Read-Only Windows PnP Device Enumeration (Observed 2026-12-14)
Executed `Get-CimInstance Win32_PnPEntity` without opening any port:

| Windows Caption | PnP Hardware Device ID | Status | Historical Note |
|---|---|---|---|
| `USB Serial Device (COM5)` | `USB\VID_303A&PID_1001&MI_00\6&17BEC379&2&0000` | `OK` | Matches Espressif ESP32-S3 native USB Serial/JTAG CDC interface (`VID 303A`, `PID 1001`). |
| `USB JTAG/serial debug unit` | `USB\VID_303A&PID_1001&MI_02\6&17BEC379&2&0002` | `OK` | Companion native USB JTAG debug endpoint on same composite device. |
| `USB-Enhanced-SERIAL CH343 (COM6)` | *(Not currently enumerated)* | `Absent` | Historical UART bridge (`VID 1A86`, `PID 55D3`); cable appears connected to the native USB port at this check. |

### Remaining Hardware Unknowns Blocking Flashing (`OVL-006H-B`)
Even though `COM5` matches Espressif `VID_303A&PID_1001`, **do not flash yet** until the owner confirms:
1. Exact devkit manufacturer, board/PCB silkscreen revision, and module metal-can markings (e.g., `ESP32-S3-WROOM-1-N16R8` vs `N8R8` vs `N4`).
2. Physical flash chip size (`16 MB` assumed in current `sdkconfig` — flashing a 16 MB partition table onto a 4 MB / 8 MB flash chip fails or corrupts boot) and PSRAM configuration (`Octal` vs `Quad`).
3. Pre-flash full flash backup plan (`esptool.py read_flash`) and recovery plan so factory/prior firmware is preserved.

---

## 3. Future Commercial Adapter Approval Checkpoint (OBDLink EX / STN2255 USB-VCP)

Before opening any physical Windows serial port with the new ELM/STN acquisition pipeline, require explicit owner review & sign-off of this checkpoint:

| Item | Required Evidence / Condition |
|---|---|
| **Adapter Model & Driver** | Exact genuine hardware model (e.g., OBDLink EX USB, STN2255 chip) + official FTDI VCP / USB serial driver version + Windows PnP Hardware ID (`VID`/`PID`) recorded read-only. Clone ELM327 v1.5/v2.1 dongles are excluded from initial approval due to ISO-TP / buffer-overflow defects. |
| **Firmware Verification** | Read adapter `ATZ` / `ATI` / `STVR` identification on bench without vehicle bus connected first (after explicit approval). |
| **Documented Permitted Operations** | Strictly `ElmOperationPolicy` allowlist only: `ATZ`, `ATE0`, `ATL0`, `ATS1`, `ATH1`, `ATSP0`, `ATDPN`, Service `01` (`00/20/40`, curated read PIDs), Service `02` frame `00`, and DTC reads `03`/`07`/`0A`. Mode `04` (clear DTCs), `08`, `09` (VIN), arbitrary `AT`/`ST`, and UDS write/security/actuation remain code-blocked. |
| **Bench Verification & Independent Reference** | Verify against an isolated desktop OBD-II ECU simulator (not a live vehicle) comparing raw transcripts & decoded values against `python-OBD` / OpenVehicleLab Python oracles (`diagnostics_oracle.py`). |
| **Expected Outcomes & Stop Conditions** | Expected: single-owner `Connecting -> Ready -> Recording -> Stopping`, prompt-framed replies, truthful `NO DATA` / malformed recording. Stop immediately on unexpected COM disconnect, framing overflow (`> 8192` chars), bus error (`CAN ERROR` / `BUS INIT`), or UI freeze. |
| **Cancellation & Disconnection** | Cancelling/clicking Stop closes/aborts the polling loop deterministically, preserves `Incomplete` session state honestly, marks displayed readings stale, and awaits resource release before permitting reconnection. |
| **Vehicle Applicability & Privacy** | UK 2011 Lexus IS250 (`4GR-FSE`) compatibility remains unverified; real captures, VINs, and COM port identifiers stay local outside Git. |

---

## 4. Real vs. Synthetic Validation Status
- **Verified offline using synthetic fixtures:** All automated unit tests, SQLite replay tests, CSV imports (`sample_generic_wide.csv`, `sample_carscanner_long.csv`), `ovl.vehicle-def.v1` definitions (`synthetic_demo_vehicle_def.v1.json`), UDS `0x19`/`0x22` captures (`SyntheticEnhancedDiagnosticSource`), and multi-session comparisons run on synthetic fixtures.
- **Real-world vehicle validation:** **Outstanding.** No real vehicle recordings, VINs, or UK 2011 Lexus IS250 (`4GR-FSE`) captures have been supplied or committed; real compatibility remains unverified.
