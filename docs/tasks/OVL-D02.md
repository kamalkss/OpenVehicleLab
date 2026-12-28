# OVL-D02 — Durable Diagnostic Evidence, Sensor Coverage and Fault Knowledge

- **Status:** Implemented for offline software review (`task/OVL-D02-diagnostic-evidence`, 2026-12-14). Gate `G0` accepted offline-only; all physical gates (`G1`–`G5`) remain unpassed.
- **Baseline:** `main` at `1b55c89601e32ea44c65f0389805ad4a8dbc29b9` (PR #26 merged; 229 ordinary .NET tests per OS).

## D01 Findings Resolution Ledger
| Finding | Summary | Resolution in OVL-D02 |
|---|---|---|
| `D01-F01` | Persistence | Implemented `ObdRawEnvelopeV1` (`ovl.obd.raw.v1` inside `RawBytes`), `SyntheticObdDiagnosticSource`, and `DiagnosticSessionReplay` over the existing 4-table SQLite store and `OVL-CANON-1` digest engine. |
| `D01-F02` | Request-response correlation | Enforced `expectedService`, `expectedPid`, `expectedFrame`, and `0x7F` NRC classification (`PositiveResponse`, `NegativeResponse`, `UnsupportedOperation`, `ResponsePending`, `UnrelatedResponse`, `MalformedResponse`, `NoResponse`, `Timeout`, `RequestNotAttempted`). |
| `D01-F03` | Freeze-frame semantics | Removed automatic `HasFreezeFrameReference` on `Stored` DTCs; added explicit Service `02` PID `0x02` (`FreezeDTC`) decoding and `DiagnosticFreezeFrameAssociation`. |
| `D01-F04` | DTC classification | Implemented exact SAE J2012 namespace ranges across `P`/`C`/`B`/`U`, adding `DtcNamespace.Reserved` (`P3A`–`P3F`, `C3`, `B3`, `U3`) and `P30`–`P33` manufacturer-specific vs `P34`–`P39` standard split. |
| `D01-F05` | Anomaly context | Grouped live `Service 01` measurements strictly by `(named SourceEcu, ClockSegmentId)`; excluded freeze frames and anonymous ECUs; emitted explicit `NotAssessed` notes when context is insufficient. |
| `D01-F06` | Capability discovery | Implemented `ObdCapabilityTracker` covering bitmap ranges `0x00`..`0xC0`, out-of-order discovery, per-ECU isolation (never merging unknown ECUs), `Supported`-but-undecoded distinction, and contradiction detection (`ObdCapabilityConflict`). |
| `D01-F07` | Research provenance | Replaced bare reference strings with `DiagnosticSourceReference` (`Publisher`, `Title`, `DocumentOrUrl`, `RevisionDate`, `RetrievalDate`, `Market`, `Applicability`, `AccessAndRedistribution`, `ClaimType`, `SupportedClaim`) and added `DiagnosticResearchPlan`. |
| `D01-F08` | Input bounds | Extracted `DiagnosticFixtureLoader` enforcing stream-capped byte reads (`<= 1 MiB`), `MaxDepth = 16`, collection caps (`<= 512` responses, `<= 64` manual DTCs), hex/text caps, and strict `[0..255]` integer validation. |
| `D01-F09` | Documentation accuracy | Reconciled `docs/architecture/DIAGNOSTICS.md` to accurately reflect `EvidenceRepresentation` (`RawBytes`, `ReportedSample`; `DiagnosticResponse` planned only). |

## UK 2011 Lexus IS250 (`4GR-FSE`) Applicability & Capability Research Matrix
Zero Lexus-specific DIDs, CAN IDs, pinouts, or thresholds are invented. All enhanced/OEM items remain `Unverified` until authorized physical/manual verification:

| Domain / Investigation | Data Category | Candidate Source / Standard | Applicability Status |
|---|---|---|---|
| Generic emissions/powertrain RPM, ECT, IAT, MAF, Fuel Trims, MIL, Stored/Pending/Permanent DTCs | Generic Standardized (`SAE J1979` / `J2012`) | Standard OBD-II Services `01`/`02`/`03`/`07`/`0A`/`06` (read-only) | Generic definitions verified offline; exact vehicle PID support bitmask requires future `G3` read-only check |
| Direct-injection HPFP rail pressure, bank-specific VVT target/actual angles, ATF temperature, cylinder misfire counters | Manufacturer-Specific (`UDS` / Enhanced `OEM`) | Authorized `lexus-tech.eu` (UK/EU `4GR-FSE`) documentation | `Unverified` (requires UK/EU TechDoc lookup; never assume US TIS equivalence) |
| Chassis / ABS / VSC / EPS wheel speeds, steering angle, yaw rate | Passive Network / Enhanced Read-Only (`G2`/`G4`) | Verified UK RHD EWD + passive CAN trace or read-only allowlisted UDS | `PhysicallyGated` / `Unverified` |
| CKP/CMP timing correlation, coil secondary/IGT/IGF, high-rate cranking voltage ripple, CAN differential waveforms | External Waveform (`OVL-015`) | Automotive oscilloscope + calibrated probes | `ExternallyMeasured` |
| Fuel pressure (low/high side verification), oil pressure, compression/leakdown, cooling IR/pressure test | External Mechanical / Electrical | Mechanical gauges / DMM + workshop procedures | `ExternallyMeasured` |

## Proposed Next Implementation (`OVL-D03`)
- **Option A — Diagnostic-First Desktop Workbench Shell (`OVL-D03`):** Build the initial read-only desktop shell around `DiagnosticSessionReplay`, `SqliteSessionStore`, and the 8 diagnostic-first views defined in `OVL-D01` (capability overview, fault-code explorer, sensor anomaly investigation, freeze-frame explorer, research panel, related signals, raw `ovl.obd.raw.v1` evidence/quality).
- **Option B — Bounded Offline Importer + Service 06/09 Calibration Expansion:** Add a bounded offline `candump` / diagnostic log importer feeding `ovl.obd.raw.v1` + `DiagnosticSessionReplay`, plus privacy-redacted local Service `09` CALID/CVN decoding.
