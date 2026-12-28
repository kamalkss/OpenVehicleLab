# 00 · OpenVehicleLab Comprehensive Engineering Audit Index

* **Audited baseline commit:** `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`Merge pull request #34 from kamalkss/fix/OVL-S1-strict-inspection-integrity`)
* **Historical baseline preserved intact:** `418c8d26daae77d9b82585fd71ab46951234c3db` in [05 · Evidence storage and replay](05_EVIDENCE_STORAGE_AND_REPLAY.md) and [06 · Desktop and user experience](06_DESKTOP_AND_USER_EXPERIENCE.md) (left byte-for-byte unmodified)
* **Safety posture:** Gate `G0` (Offline Software) accepted; physical safety gates `G1`–`G5` remain **unpassed**. Zero physical serial ports, vehicles, CAN buses, or ESP32 boards were accessed during this audit.

## Audit document map

| Document | Scope | Key baseline status / top findings |
|---|---|---|
| [01 · Architecture and boundaries](01_ARCHITECTURE_AND_BOUNDARIES.md) | Solution graph, `CoreDependencyGuard`, safety/replay isolation, `CODE_STYLE.md`, packaging/docs sync | `Core` & `Protocol` clean (`0` external deps); `F-A1` (High: `session.sqlite` vs `session.ovl.sqlite`), `F-P1` (Medium) |
| [02 · Core domain and protocols](02_CORE_DOMAIN_AND_PROTOCOLS.md) | Provenance, quality truth table, `ClockSegment`, `OVL-CANON-1`, `OVL-INTERP-1`, `OVL-WIRE-1` | Strong binary/hash & COBS/CRC-32C invariants; `F-C1` (Low: `%` vs `pct` unit rule) |
| [03 · Diagnostics, OBD, UDS, and applicability](03_DIAGNOSTICS_OBD_UDS_AND_APPLICABILITY.md) | 35+ OBD PIDs, DTCs, UDS `0x19`/`0x22`, `VehicleDefinitionLoader`/`Evaluator`, CSV, guided/history/compare | Sound ECU/frame isolation; `F-DG1` (Medium: timed CSV missing timestamp), `F-DG2`, `F-DG3` |
| [04 · Acquisition, real-time behaviour, and performance](04_ACQUISITION_REALTIME_AND_PERFORMANCE.md) | `BoundedEvidenceIngress`, `RecordingCoordinator`, `DedicatedSqliteSessionWriter`, `Elm*`, `OVL-S1` benchmarks | Sound byte+count backpressure; `F-R1` (Low: pre-query `ticks` vs post-reply UTC), `F-R2` (Low: logical quota margin) |
| [05 · Evidence storage and replay](05_EVIDENCE_STORAGE_AND_REPLAY.md) | *(Historical `418c8d2` baseline, untouched)* | At `ea73ebd`: **`F-S1` Resolved** (`OVL-S1`), **`F-S2` Preflight Resolved** (`OVL-S1`), **`F-S3` Open** |
| [06 · Desktop and user experience](06_DESKTOP_AND_USER_EXPERIENCE.md) | *(Historical `418c8d2` baseline, untouched)* | At `ea73ebd`: **`F-D1`–`F-D5` Open**; compounded by newly surfaced **`F-A1`** (`DesktopSessionService.ListSessionIds`) |
| [07 · Firmware and ESP32 integration](07_FIRMWARE_AND_ESP32_INTEGRATION.md) | `firmware/protocol`, `firmware/app/capture`, `esp32s3_synthetic`, `AcquireCommand`, `UsbSyntheticAcquisitionWorkflow` | Clean C++17 zero-heap protocol & one-shot `OVLC` trigger; `F-FW1` (Blocked/Medium), `F-FW2` (Low) |
| [08 · Security, privacy, resource limits, and cancellation](08_SECURITY_PRIVACY_AND_RESOURCE_LIMITS.md) | Path/ZIP/JSON/CSV/URL bounds, Git privacy, cancellation & fault propagation | Bounded parsers & strict HTTPS; **`F-S4`** (Medium: `InspectAsync` `kind=1/2` parity), `F-SEC1` (Low) |
| [09 · Testing and verification report](09_TESTING_AND_VERIFICATION_REPORT.md) | Executed Release build, `.NET` solution tests (`335/338` default, `338/338` with `OVL_NATIVE_PRODUCER_PATH`), unrun checks | `Core.Tests` 125/125, `Storage.Tests` 137/137 (+4 explicit); **`F-T1`** (Medium: unbuilt native C++ binary in clean worktree) |
| [10 · Hardware readiness, publication, and future AI/ML](10_HARDWARE_READINESS_AND_FUTURE_AI_ML.md) | `G0`–`G5` gate matrix, `OVL-017` readiness, `OVL-015` waveform & `OVL-016` isolated MCP readiness | Physical gates `G1`–`G5` blocked; `LICENSE`/notices/history audit pending for `OVL-017` |
| [11 · Prioritized findings and remediation roadmap](11_PRIORITIZED_FINDINGS_AND_ROADMAP.md) | Consolidated 21-item findings register (`F-S1`–`S4`, `F-D1`–`D5`, `F-A1`, `F-DG1`–`3`, `F-R1`–`2`, `F-FW1`–`2`, `F-SEC1`, `F-T1`, `F-P1`, `F-C1`) & Waves 1–3 | Recommends `OVL-S3` + `F-S4` -> Desktop `F-A1` + `F-D1`–`D5` -> Core/Test polish |

## Executive summary

* **What PR #34 (`OVL-S1`) achieved by `ea73ebd`:** Closed `F-S1` (strict inspection now reconciles cursor, records, clock segments, quality events, and lifecycle invariants via shared `SqliteSessionIntegrityValidator` + `SessionIntegrityRules`) and closed the `F-S2` recovery preflight hole (`RecoverAsync` now validates via `Mode=ReadOnly` before opening `ReadWrite`).
* **Highest-priority open software issues:**
  1. **`F-A1` (High, newly surfaced):** `DesktopSessionService.ListSessionIds` and `MainWindow.OpenDatabaseButton_Click` search for `"session.sqlite"` instead of `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`), breaking `Open Workspace` and leaving the Desktop session dropdown empty on all real/CLI/demo workspaces.
  2. **`F-D1`–`F-D5` (High/Medium, open from `418c8d2`):** `AcquisitionMonitor` status/age/shutdown races and `MainWindow` cross-workspace duplicate session ID / exception handling gaps remain open.
  3. **`F-S3` & `F-S4` (Medium):** JSON sidecar stores (`LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, `LocalResearchNoteStore`) remain vulnerable to concurrent write loss and unbounded reads (`F-S3`); `InspectAsync` still skips `kind=1` (`SyntheticSample`) and `kind=2` (`RawBytes`) payload-column validation checked during `ReadRecordsAsync` (`F-S4`).

---

## Post-Batch-02 Integrated Status Addendum (`integration/ovl-batch-02-reliability` @ `9ddb354`)

*(Historical baseline findings above remain preserved against `ea73ebd` and `418c8d2`; `05_EVIDENCE_STORAGE_AND_REPLAY.md` and `06_DESKTOP_AND_USER_EXPERIENCE.md` remain byte-for-byte unchanged.)*

- **Integrated / Software Verified on `integration/ovl-batch-02-reliability` (`9ddb354`) — Awaiting Owner Acceptance:** `F-S1`, `F-S2` (preflight), `OVL-S1` Finding `V1` (`OpenTerminalSnapshot` FR-6 ordering), `F-S3` (`OVL-S3`), `F-A1` (`session.ovl.sqlite`), `F-D1`–`F-D5` (`OVL-D1`–`OVL-D5`), and Wave 4 cross-agent review fixes `F-W4-1`–`F-W4-8`. Verified cleanly on `.NET 10.0.405` (`440/440` solution tests across all 5 test projects + `DesktopReplaySmoke.cs` exit `0` + 3 benchmarks; `0` build warnings/errors).
- **Remaining Open Software Backlog:** `F-S4` (`InspectAsync` `kind=1/2` column validation), `F-DG1`, `F-T1` (native C++ producer binary in fresh worktrees), `F-P1` (`OVL-017` `LICENSE` / `THIRD-PARTY-NOTICES` / history audit), and `Low` items (`F-C1`, `F-DG2`, `F-DG3`, `F-R1`, `F-R2`, `F-FW2`, `F-SEC1`).
- **Blocked / Hardware-Gated (`G1`–`G5` Unpassed):** `F-FW1` and all physical serial/CAN/vehicle tasks (`OVL-007`–`015`). See [`docs/implementation/BATCH-02/00_EXECUTIVE_SUMMARY.md`](../implementation/BATCH-02/00_EXECUTIVE_SUMMARY.md).
