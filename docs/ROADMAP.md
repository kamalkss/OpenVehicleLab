# Delivery Roadmap — Proposed Release Plan

- **Status:** Active local-first Windows diagnostic workbench roadmap (2026-12-17). Product v0.1 (`OVL-001`–`OVL-005-R`, Gate `G0` offline-only), `OVL-006`, `OVL-006B`/`R`, `OVL-006H-A`/`B` software readiness, `OVL-D01` (PR #26), `OVL-D02` (PR #27), `OpenVehicleLab.Desktop` (PR #28–#33), `OVL-S1` (PR #34), and **Batch 02** (`OVL-S1` verification reconciliation + Finding `V1` FR-6 fix, `OVL-S3` cross-process JSON locking, `F-A1` workspace `session.ovl.sqlite` fix, and Desktop hardening `OVL-D1`–`OVL-D5`; PR #35, merge commit `e5af2ae`) are merged on `main`. **Batch 03A** (audit-finding remediation, security and publication readiness) is in progress and not yet merged. All physical automotive safety gates (`G1`–`G5`) remain **unpassed**. Appearance on this roadmap is **not** authorization to execute a task.
- **Versioning note:** Architecture document revisions (e.g., Architecture v0.3) are independent of product release numbers (`Product v0.1` baseline `OVL-001`–`OVL-005` is merged and Gate `G0` offline-accepted on `main`; Product v0.2/v0.3 slices remain in incremental delivery).
- **Parallel tracks:** Software progress (Track A), practical vehicle data (Track B), and custom embedded ESP32 engineering (Track C) share Core evidence contracts without forcing artificial blocking, while preserving all safety gates in [docs/SAFETY.md](SAFETY.md).

---

## Product v0.1 — Honest Recorder (Track A, offline only)

Hardware-free offline evidence engine and CLI (`OVL-001`–`005`):

| Task | Scope | Prerequisites / Gate |
|---|---|---|
| [OVL-001](tasks/OVL-001.md) | Architecture consolidation, `.gitignore` remediation, proposed ADR 0002, normative contracts & task alignment | Owner review & acceptance |
| [OVL-002](tasks/OVL-002.md) | Minimal `.NET 10` solution (`Core`, `Cli`, `Core.Tests`), SDK/build policy, architecture boundary test, offline CI | OVL-001 owner acceptance + authorization |
| [OVL-003](tasks/OVL-003.md) | Evidence/quality/clock types, single-use source port, deterministic simulator, minimal synthetic binary payload, canonical spec encoder | OVL-002 acceptance |
| [OVL-004](tasks/OVL-004.md) | `Storage.Sqlite` + `Storage.Tests`, count+byte bounded ingress, dedicated single writer, 4-table raw schema, commit cursor, lifecycle & crash recovery | OVL-003 acceptance |
| [OVL-005](tasks/OVL-005.md) | Deterministic replay, evidence & interpretation digests (`v1`/`v2` synthetic reinterpretation proof), `inspect`, CSV export, cross-OS CI determinism check | OVL-004 acceptance; Gate `G0` |

## Product v0.2 — Diagnostic Intelligence & Reinterpretation Lab (Track A + Track B offline)

Proposed post-v0.1 slices (each requires separate task brief and owner authorization):
- **[OVL-D01](tasks/OVL-D01.md) (Merged PR #26):** Diagnostic-first foundation — 23-domain capability catalogue, vehicle/ECU applicability model, offline SAE J1979/J2012 DTC & PID decoders, versioned local knowledge & synthetic anomaly rules, `ovl diagnose` vertical slice, and 11 independent diagnostic fixtures.
- **[OVL-D02](tasks/OVL-D02.md) (Merged PR #27, fixes merged PR #28):** Durable diagnostic evidence (`ovl.obd.raw.v1` in SQLite + `DiagnosticSessionReplay`), D01 defect remediation (`D01-F01`–`F09`), specialized handler correlation & bounded replay fixes, multi-ECU multi-range discovery, Service 01/02/06/03/07/0A, and 17 independent diagnostic fixtures.
- **Windows Diagnostic Workbench (`OpenVehicleLab.Desktop`, Current):** WPF desktop application (`PR #28`–`#31` + Vehicle History & Session Comparison) featuring 35 single-value SAE J1979 PIDs plus multi-field PID `0x03` Fuel-System Status and `0x14–0x3B` O2/AFR decoders ([docs/reference/SUPPORTED_PIDS.md](reference/SUPPORTED_PIDS.md)), 24 curated DTC entries (`ovl.knowledge.generic-curated.v3`), CSV import (`GenericWide` & `CarScannerLong`) with selectable analysis windows, validated local JSON vehicle definition packs (`ovl.vehicle-def.v1` — self-attested packs capped below `VerifiedApplicable`), offline UDS `0x19`/`0x22` decoding (`ovl.uds.raw.v1`), guided multi-session investigations (`%LOCALAPPDATA%\OpenVehicleLab\guided-investigations.json`), local vehicle history & `UserDesignated` reference recordings (`%LOCALAPPDATA%\OpenVehicleLab\vehicle-history.json`), deterministic two-session signal statistics & comparison overlays, cross-session fault recurrence, and local Research Notes ([Research & Licensing Notes](research/VEHICLE_DEFINITIONS_AND_GUIDED_DIAGNOSTICS.md), [Practical Acquisition & Hardware Preflight](research/PRACTICAL_ACQUISITION_AND_HARDWARE_PREFLIGHT.md)). Note: OBDb `CC BY-SA 4.0` datasets are not bundled, Torque Pro / OBD Fusion vendor quirks remain unverified, and Lexus IS250 (`4GR-FSE`) real-world captures remain unobtained.
- Declarative versioned synthetic/documented definitions and `reinterpret` CLI workflow.
- Semantic session and interpretation diff (`diff`).
- Self-contained offline static HTML report (visible chart gaps, quality legend, provenance, zero remote assets/servers).
- Bounded offline file importers (Track B: untrusted scan-tool CSV / diagnostic logs / oscilloscope exports, kept outside Git for real data).
- Expanded synthetic scenario library and redacted `doctor` diagnostics.
- **Public release readiness review (`OVL-017`):** May be considered after v0.2; requires explicit license selection, full Git history/PR/log audit, privacy & claims review, and explicit owner approval ([docs/PUBLICATION.md](PUBLICATION.md)).

## Product v0.3 — Diagnostic Workbench (Track A)

- **OVL-012 (Revised to Diagnostic-First):** Previous generic `OVL-012-A` chart-first desktop spike is superseded by diagnostic-first workbench requirements in [OVL-D01](tasks/OVL-D01.md): capability overview (23 domains), fault-code explorer, sensor investigation, freeze-frame explorer, research panel, related signals, potential causes, original raw evidence, and quality/uncertainty views. Core remains UI-independent.

## Future Physical Acquisition (Tracks B & C — All Gates Unpassed)

- **Track B — Practical vehicle data:** Exact target vehicle verification (`OVL-009`: private local UK/RHD 2011 Lexus IS250 `4GR-FSE` EWD, DLC pinout, accessible network/gateway policy, bit rate, and ECU calibration kept strictly outside Git per [G2 Passive Acceptance Spec](hardware/single-bus/G2_PASSIVE_ACCEPTANCE_SPEC.md)), reviewed read-only acquisition via an existing reputable interface (`OVL-011`, Gate `G3`), and reference comparisons.
- **Track C — Embedded ESP32 engineering:** Exact board/SDK inventory and USB/wire framing spike with C++/C# golden vectors (`OVL-006`), electrical protection review and isolated bench verification (`OVL-007`, Gate `G1`), passive bench adapter integration (`OVL-008`), and passive vehicle session (`OVL-010`, Gate `G2` — **unpassed**; requires accepted `G1` evidence, bench requalification of the exact protected unit, independent electrical approval, private `OVL-009` applicability, one stationary observation window, and reference scan-tool alignment per [G2 Passive Acceptance Spec](hardware/single-bus/G2_PASSIVE_ACCEPTANCE_SPEC.md)).

## Future Advanced Diagnostics (Deferred)

- Read-only DTC/freeze-frame evidence reporting (`OVL-013`, no clearing).
- Enhanced manufacturer profiles with documented rights, exact applicability, and reference validation (`OVL-014`, Gate `G4`).
- Oscilloscope waveform import, calibration, and signal analysis (`OVL-015`, Gate `G5` for physical work).
- Evidence-based diagnostic findings and isolated read-only MCP snapshot analysis (`OVL-016`, security/adversarial evaluation required).
