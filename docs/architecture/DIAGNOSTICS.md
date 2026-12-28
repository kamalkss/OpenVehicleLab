# Diagnostic-First Architecture & Investigation Design (`OVL-D01`)

- **Status:** Active architectural foundation (`OVL-D01`, 2026-12-14). Offline software-only (`G0` scope); physical gates `G1`–`G5` remain unpassed.
- **Related:** [ARCHITECTURE.md](../ARCHITECTURE.md) · [CAPABILITY_CATALOGUE.md](../product/CAPABILITY_CATALOGUE.md) · [EVIDENCE.md](../contracts/EVIDENCE.md) · [CANONICAL.md](../contracts/CANONICAL.md) · [SAFETY.md](../SAFETY.md)

---

## 1. Architectural Alignment

OpenVehicleLab prioritizes **fault investigation across accessible sensors/ECU measurements** and **comprehensive DTC research/root-cause analysis** while keeping the existing **local-first modular monolith** intact (`Core` -> zero external I/O or OS dependencies; `Storage.Sqlite`, `Adapters.*`, `Cli`, and future `Desktop` depend inward toward `Core`).

- **No empty assemblies or speculative frameworks:** `OVL-D01` lives in `OpenVehicleLab.Core.Diagnostics` and `OpenVehicleLab.Cli` without creating new `.csproj` assemblies, graph databases, or generic plugin frameworks.
- **No silent contract drift:** `OVL-CANON-1`, `OVL-INTERP-1`, and `OVL-WIRE-1` binary formats and golden digests remain untouched.

---

## 2. Diagnostic Separation & Semantics

### 2.1 Separating Entity Kinds (`DiagnosticEntityKind`)
A single reported number or code never collapses physical hardware with ECU interpretation:
- `PhysicalSensor`, `ActuatorFeedback`, `EcuCalculatedMeasurement`, `EcuState`, `NetworkSignal`, `DiagnosticTroubleCode`, `DerivedMeasurement`, `ExternalInstrumentMeasurement`, `PhysicalComponent`, `DiagnosticFinding`.

### 2.2 Explicit Coverage States (`DiagnosticAssessmentState`)
Reading all accessible PIDs never marks the whole vehicle checked. Unchecked, restricted, or externally verified areas carry explicit states:
`NotAssessed`, `Unverified`, `Unsupported`, `Unavailable`, `Inaccessible`, `ExternallyMeasured`, `Assessed`.

### 2.3 Vehicle & ECU Applicability Model (`VehicleApplicabilityProfile`)
Tracks `ProfileId`, `ProfileVersion`, `Manufacturer`, `Model`, `ModelYear`, `Market`, `Engine`, `Transmission`, `EcuIdentity`, `Calibration`, `DiagnosticProtocol`, and `IsVerified`.
- **Unknown stays unknown:** Missing attributes remain `null` (`VehicleApplicabilityProfile.Unknown`), and similar models/markets are never silently assumed compatible.
- **Initial reference vehicle:** The owner's reference vehicle is a **UK 2011 Lexus IS250 (`4GR-FSE`)**. Exact enhanced ECU addresses, DIDs, calibrations, and manufacturer fault definitions remain **unverified**; zero Lexus-specific identifiers or scalings are invented in `OVL-D01`.

---

## 3. Generic OBD & Enhanced UDS Read-Only Roadmaps

### 3.1 Generic OBD-II Roadmap (SAE J1979 / J2012 — Read-Only)
Planned software interpretation (strictly read-only; zero request transmission in `OVL-D01`; zero Service `04` clear or actuator control):
- **Service `01`:** Current powertrain data + `PID 0x00`/`0x20`/... supported-PID bitmasks (`Unsupported` never becomes `0`). *(Selected offline decoding implemented in `ObdPidDecoder` for `0x05`, `0x0C`, `0x0D`, `0x0F`, `0x10` + `0x00` mask.)*
- **Service `02`:** Freeze-frame data (`frameNumber` preserved alongside `PID`). *(Implemented offline for the same selected PIDs.)*
- **Service `03` / `07` / `0A`:** Stored, pending, and permanent DTCs. *(CAN count-prefixed `0x43`/`0x47`/`0x4A` + `0x7F` NRC implemented offline in `ObdDtcParser`.)*
- **Service `06`:** On-board monitoring test results (future vertical slice; preserves test limits/TID/MID).
- **Service `09`:** Vehicle information (VIN, CALID, CVN — privacy-redacted before any export/sharing).

### 3.2 Enhanced UDS Roadmap (ISO 14229 / ISO 15765-2 — Read-Only, Deferred to G3/G4)
- Planned read-only services only: `0x19` (`ReadDTCInformation`, preserving status byte + failure type byte + extended data/snapshot references) and `0x22` (`ReadDataByIdentifier` with exact verified applicability allowlist).
- Multi-frame transport requires bounded ISO-TP (ISO 15765-2) reassembly decoupled from UDS codec logic (`python-can-isotp` / `python-udsoncan` architectural pattern).
- **Explicit exclusions:** Arbitrary service execution, `0x27` SecurityAccess, `0x10` programming/non-default session escalation, `0x14` ClearDiagnosticInformation, `0x2E`/`0x31`/`0x2F` write/routine/IO control.

---

## 4. Core Diagnostic Models

1. **Diagnostic Trouble Code (`ParsedDiagnosticTroubleCode`):** Keeps `RawBytes`, `CodeFormat`, `Namespace` (`SaeJ2012Standard` vs `ManufacturerSpecific` vs `RawProtocolSpecific`), `DisplayCode`, `ReportingEcu`, `StatusCategory` (`Stored`/`Pending`/`Permanent`/`ManualEntry`), `ProtocolStatusByte`, `FailureTypeByte`, `HasFreezeFrameReference`, `SourceResponseHex`, `DecoderId`, and `DecoderVersion`. Unknown and `P1xxx` codes remain unmapped rather than guessed.
2. **Sensor Definition & Measurement (`DecodedDiagnosticMeasurement`):** Pairs stable `SignalId`, `DiagnosticEntityKind`, `SourceEcu`, `ServiceId`, `ParameterId`, `FrameNumber`, `CapabilityAvailability`, `SampleValidity`, exact `FixedPointValue`, `Unit`, `RawResponseHex`, `DecoderId`, `DecoderVersion`, `DefinitionVersion`, and `FailureReason` (never claiming a full DBC/ODX replacement).
3. **Diagnostic Rules (`SyntheticSensorAnomalyRules` / `DiagnosticAnomalyFinding`):** Contract covers out-of-range, rate of change, stuck measurement, noise, drift, delayed response, missing observations, cross-sensor disagreement, requested vs measured, and historical baseline deviation — each declaring `RuleId`, `RuleVersion`, `IsSyntheticDemonstration`, `SupportingEvidence`, `ContradictoryOrAlternativeExplanations`, `MissingEvidence`, and `Limitations`. `OVL-D01` implements two illustrative synthetic demo rules (`ovl.rule.demo.ect_out_of_range`, `ovl.rule.demo.stuck_ect_during_run`), explicitly labeled unvalidated.
4. **Diagnostic Knowledge (`DiagnosticKnowledgeBase` / `DiagnosticKnowledgeEntry`):** Small versioned declarative table (`ovl.knowledge.generic-demo.v1`) linking `Code`, `Namespace`, `Title`, `Summary`, `ReviewStatus`, `ApplicableScope`, `PotentialCauses`, `RelatedComponents`, `RelatedSignals`, `OperatingConditions`, `RecommendedInvestigations`, `SafetyImplications`, and `References` — without graph-database overhead or conflating causes with confirmed diagnosis.

---

## 5. Persistence, Provenance & Compatibility Strategy

- **Existing contracts preserved:** `OVL-CANON-1`, `OVL-INTERP-1`, and `OVL-WIRE-1` remain unchanged for `OVL-003`–`OVL-006H-B`.
- **How diagnostic evidence fits `EVIDENCE.md`:**
  - `EvidenceRepresentation` currently implements `RawBytes` and `ReportedSample`; `DiagnosticResponse` is a **planned** future representation noted in `EVIDENCE.md`, not an implemented enum member.
  - Original OBD/UDS responses are persisted immutably inside existing `RecordKind.RawBytes` using the versioned `ovl.obd.raw.v1` envelope (`ObdRawEnvelopeV1`), keeping `PayloadKind`, `EcuVerification`, `SourceEcu`, optional `RequestedService`/`RequestedParameter`/`RequestedFrame`, optional `TransportContext`, and raw application bytes separate from CAN transport timing and without modifying `OVL-CANON-1`, `OVL-INTERP-1`, or `OVL-WIRE-1`.
  - `DiagnosticSessionReplay` verifies canonical `EvidenceDigest` in a single read-only snapshot pass and feeds `OfflineDiagnosticInvestigator`, preserving authoritative `AppendIndex`, `ClockSegmentId`, `TimestampTicks`, and `SourceSequence` references (`DiagnosticEvidenceReference`) on every decoded measurement, DTC, freeze-frame association, and anomaly finding.
  - Request-response correlation (`expectedService`, `expectedPid`, `expectedFrame`) separates `PositiveResponse`, `NegativeResponse`, `UnsupportedOperation`, `ResponsePending`, `UnrelatedResponse`, `MalformedResponse`, `NoResponse`, `Timeout`, `RequestNotAttempted`, and `UnverifiedApplicability`.
  - Freeze-frame association is established exclusively when Service `02` PID `0x02` (`FreezeDTC`) is observed; stored DTC status alone never implies freeze-frame availability.

---

## 6. Future Online Research Boundary (Design Only — Not Implemented in OVL-D01)

When online technical research is eventually authorized in a separate slice:
- **User-authorized per query:** Exact vehicle context (e.g., Year/Make/Model/Engine/Market) and target fault code only; **never** automatically upload VIN, registration plate, private recordings, or location history.
- **Untrusted input boundary:** Retrieved TSBs, recalls, or web content are untrusted data (`PublicationDate`, `RetrievalDate`, `Authority`, `ApplicabilityCheck`, `ContradictoryFindings`); no retrieved document or LLM output can ever trigger hardware commands.
- **Offline-first cache:** Permitted/licensed sources cached locally with explicit citations and review status so investigations work offline.

---

## 7. Diagnostic Output Honesty Contract

Every `DiagnosticInvestigationReport` and `ovl diagnose` output strictly separates:
1. Observed raw inputs (`ObservedRawResponses`)
2. ECU-reported or manually entered codes (`ReportedDtcs`)
3. Independently calculated measurements & findings (`DecodedMeasurements`, `CalculatedFindings`)
4. Versioned knowledge statements (`DtcKnowledgeMatches`)
5. Competing alternatives & missing evidence (`MissingInformation`, `ContradictoryOrAlternativeExplanations`)
6. Recommended physical/professional checks (`FurtherInvestigation`) & `ExplicitLimitations`

Reports **never** emit fabricated numeric confidence scores, **never** imply absent DTCs mean a healthy vehicle, and **never** recommend part replacement solely from a DTC.

---

## 8. Failure Analysis Ledger (19 Failure Modes)

| # | Failure Mode | Detection | Mitigation | Verification | Remaining Risk |
|---|---|---|---|---|---|
| 1 | Wrong vehicle profile | Unmatched MY/market/engine metadata on `VehicleApplicabilityProfile` | `Unknown` remains explicit (`IsVerified = false`); disallow silent cross-model fallback | Unit tests verify `Unknown` defaults & unverified warning in report | User manually selects wrong profile |
| 2 | Incorrect ECU identity | Source CAN/ECU ID (`7E8` vs `7E9`) recorded verbatim on every response | Preserve `SourceEcu` per DTC/measurement; per-ECU PID `00` masks | Multi-ECU fixture (`multi_ecu_dtcs`) & tests | Gateway translation can mask physical ECU address |
| 3 | Unsupported diagnostic service | `0x7F <sid> <nrc>` or PID `00` bitmask zero bit | Map to `CapabilityAvailability.Unsupported` / `SampleValidity.Missing` with `Value = null` | `unsupported_sensor` & `missing_sensor_response` fixtures | ECU firmware bugs returning bogus positive payload |
| 4 | Unknown DTC | Code absent from `DiagnosticKnowledgeBase` | Return `null` match; emit explicit `MissingInformation` & investigation step | `unknown_standard_dtc` (`P0999`) fixture & tests | Limited local demo KB coverage |
| 5 | Wrong code namespace | Second char (`1`/`3`) classified `ManufacturerSpecific` | `DiagnosticKnowledgeBase.Lookup` restricts lookup to `SaeJ2012Standard` | `manufacturer_specific_dtc` (`P1400`) fixture & tests | `P3xxx` edge-range split requires full SAE J2012 table |
| 6 | Incorrect sensor scaling | Cross-check formulas against independent Python oracle | Pure integer `FixedPointValue` math + `DefinitionVersion` tag | `diagnostics_oracle.py` + `ObdPidDecoderTests` | Unverified OEM DIDs outside standard J1979 |
| 7 | Incorrect unit | Explicit `Unit` string bound to every PID definition | Standard SI/automotive units (`degC`, `rpm`, `km/h`, `g/s`) | Oracle vs C# field-by-field comparison | User misreads imperial vs metric external gauges |
| 8 | Missing measurement | Negative response `0x7F` or absent response | `SampleValidity.Missing`, `Value = null` (never numeric `0`) | `missing_sensor_response` fixture | Intermittent drop between polls still leaves temporal gap |
| 9 | Invalid measurement | Wrong byte length or unexpected SID | `SampleValidity.Invalid`, `Value = null`, entry in `MalformedResponses` | `malformed_response` fixture | Plausible-looking corrupted CAN frame passing DLC check |
| 10 | Stale measurement | Freshness depends on clock segment & capture age | Keep monotonic ticks & `FreshnessEvaluator` separate from raw bytes | Existing `ClockModelTests` + future live OBD clock segment | Demo fixture envelopes lack live timestamps |
| 11 | Misleading freeze-frame association | Service `02` carries explicit `FrameNumber` | Keep `FrameNumber` on `DecodedDiagnosticMeasurement`; don't auto-link to unrelated DTCs | `freeze_frame_evidence` fixture (`frame=0`) | Multi-DTC ECU may retain freeze-frame from earlier fault only |
| 12 | Contradictory technical sources | Findings/knowledge keep `References` & `ContradictoryOrAlternativeExplanations` | Require supporting + alternative explanations on every rule finding | `SyntheticSensorAnomalyRules` structure + review | Manual reconciliation needed when OEM TSBs conflict |
| 13 | Inapplicable technical bulletin | Market/MY/engine mismatch (e.g., US Lexus TSB vs UK 2011 IS250) | `VehicleApplicabilityProfile` tracks `Market` & `ApplicableScope` warning | Documented in research strategy & applicability rules | Automated TSB ingestion not yet implemented |
| 14 | Malformed imported data | Invalid hex, odd length, oversized fixture (`> 1 MiB`), truncated response | Bounded file read + non-throwing parse errors in `MalformedResponses` | `malformed_response` & invalid manual `--dtc` tests | Future binary/CSV importers need full fuzzing |
| 15 | Unlicensed knowledge | License audit recorded before adding third-party data | Zero GPL/CC-BY-NC-SA tables copied; small clean-room generic entries only | `OPEN_SOURCE_ECOSYSTEM.md` license table | External users importing unvetted files locally |
| 16 | Untrusted research content | Treat all external docs/LLM summaries as untrusted data | Zero hardware/execution authority from docs; explicit citations required | Architecture boundary & `SAFETY.md` | Prompt injection in future online search (deferred) |
| 17 | False-positive diagnostic finding | Stuck-ECT rule triggered on short already-warm capture | `IsSyntheticDemonstration = true`, explicit alternative explanations & limitations | `sensor_anomaly_without_dtc` test & review | Unvalidated demo thresholds before real vehicle logs |
| 18 | False-negative diagnostic finding | Healthy-looking PIDs/zero DTCs mask mechanical fault | Explicit limitation: absent DTC != healthy; unmonitored systems stay `NotAssessed` | `sensor_anomaly_without_dtc` + `CAPABILITY_CATALOGUE.md` | User ignoring `NotAssessed` / missing checks |
| 19 | Unsupported certainty claims | Numeric percentages or "replace part X" wording | Zero numeric confidence scores; explicit `ExplicitLimitations` on every report | Report assertions in `OfflineDiagnosticInvestigatorTests` | Misinterpretation by reader without workshop training |
