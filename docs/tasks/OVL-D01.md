# OVL-D01 — Diagnostic-First Architecture and Initial Diagnostic Intelligence

- **Status:** Implemented for offline software review (`task/OVL-D01-diagnostic-foundation`, 2026-12-14). Gate `G0` accepted offline-only; all physical gates (`G1`–`G5`) remain unpassed.
- **Baseline:** `main` at `6e6eb398de7e7c498008d9460b37e6a5688312bc` (PR #25 merged; 210 ordinary .NET tests).
- **Supersedes:** Proposed generic desktop spike `OVL-012-A` (re-scoped to diagnostic-first desktop requirements below).

## Primary Objectives
1. **Sensor & ECU Fault Investigation:** Investigate abnormal behaviour across every accessible vehicle sensor, ECU measurement, and relevant system without confusing signal abnormality with sensor failure or assuming unchecked systems are healthy.
2. **DTC Investigation & Research:** Read, preserve, and research diagnostic trouble codes to establish meaning, potential causes, corroborating signals, and further physical checks while preserving unknown and manufacturer-specific codes honestly.

## Delivered in `OVL-D01` (Offline Only)
- **Diagnostic Core (`src/OpenVehicleLab.Core/Diagnostics/`):**
  - `DiagnosticAssessmentState` & `DiagnosticEntityKind` separating coverage states and physical/ECU/derived/external entities.
  - `VehicleApplicabilityProfile` keeping missing identity explicit (`Unknown`; UK 2011 Lexus IS250 `4GR-FSE` recorded as unverified reference vehicle with zero invented identifiers).
  - `ObdDtcParser` & `ParsedDiagnosticTroubleCode`: manual SAE J2012 validation + CAN SAE J1979 Services `03`/`07`/`0A` + `0x7F` negative-response and malformed-frame preservation.
  - `ObdPidDecoder` & `DecodedDiagnosticMeasurement`: Services `01`/`02` decoding for PIDs `0x05`, `0x0C`, `0x0D`, `0x0F`, `0x10` + `0x00` support bitmasks (`Unsupported` / `Missing` never rendered as `0`).
  - `DiagnosticKnowledgeBase` & `DiagnosticKnowledgeEntry`: small versioned local generic table (`ovl.knowledge.generic-demo.v1`); unknown and `P1xxx` codes remain unmapped.
  - `SyntheticSensorAnomalyRules` & `OfflineDiagnosticInvestigator`: deterministic synthetic demo rules (including sensor anomaly without DTC) + structured report separating observations, ECU reports, calculations, knowledge, gaps, and limitations.
- **Offline CLI Entry Point:** `ovl diagnose [--dtc <code>] [--fixture <path> [--case <case-id>]]` (zero hardware access).
- **Independent Fixtures & Oracle:** 11 reviewed scenarios in `fixtures/synthetic/diagnostics-v1/diagnostic_fixtures.json` verified independently by `fixtures/synthetic/diagnostics-v1/diagnostics_oracle.py`.
- **Architecture, Capability Catalogue, Failure Analysis & Source Strategy:** Documented in [docs/architecture/DIAGNOSTICS.md](../architecture/DIAGNOSTICS.md), [docs/product/CAPABILITY_CATALOGUE.md](../product/CAPABILITY_CATALOGUE.md), and [docs/research/OPEN_SOURCE_ECOSYSTEM.md](../research/OPEN_SOURCE_ECOSYSTEM.md).

## Revised Diagnostic-First Desktop Requirements (Superseding Generic `OVL-012-A`)
When the desktop workbench slice (`OVL-D02` / revised `OVL-012`) is authorized next, it must prioritize diagnostic intelligence built directly on `OpenVehicleLab.Core.Diagnostics` and durable SQLite sessions rather than generic charts:
1. **Vehicle Capability Overview:** Display all 23 diagnostic domains with explicit `DiagnosticAssessmentState` badges (`Assessed`, `NotAssessed`, `Unsupported`, `Unavailable`, `Inaccessible`, `ExternallyMeasured`), preventing false "all green" vehicle impressions.
2. **Fault-Code Explorer:** List raw DTC bytes, namespace (`SaeJ2012Standard` vs `ManufacturerSpecific`), status (`Stored`/`Pending`/`Permanent`), reporting ECU, and unmapped unknown states.
3. **Sensor Investigation & Anomaly View:** Show decoded signals alongside `Availability`, `Validity`, entity kind, rule findings (including anomalies without DTCs), and competing explanations.
4. **Freeze-Frame Explorer:** Inspect Service `02` freeze-frame snapshots linked by frame number and ECU context without conflating them with live continuous telemetry.
5. **Diagnostic Research Panel:** Display versioned local knowledge entries, citations, review status, market/vehicle applicability warnings, and user-authorized research queries (zero automatic VIN/location upload).
6. **Related Signals & Potential Causes:** Cross-link a selected DTC to corroborating sensor signals, physical components, and required non-destructive verification tests.
7. **Original Evidence & Quality/Uncertainty:** Keep verbatim hex/raw bytes, `AppendIndex`, `ClockSegment`, completeness gaps, and explicit missing-evidence checklists one click away from every finding.
8. **Supporting Charts:** Time-series plots render `Missing`/`Unsupported` gaps explicitly as supporting evidence only.

## Proposed Next Implementation (`OVL-D02`)
- **Option A (Offline Diagnostic Persistence & Replay Integration):** Persist synthetic OBD-II/UDS `DiagnosticResponse` sessions into the existing 4-table SQLite schema (`ovl.obd.raw.v1`), add `ovl simulate --scenario obd-diagnostic-demo` / `ovl diagnose --workspace <path> --session <id>` replay integration, and validate canonical preservation without altering `OVL-CANON-1` v0.1 behavior.
- **Option B (Diagnostic-First Desktop Workbench Foundation):** Build the initial read-only desktop shell around the 8 diagnostic-first views above consuming `OpenVehicleLab.Core.Diagnostics` + `SqliteSessionStore`.
