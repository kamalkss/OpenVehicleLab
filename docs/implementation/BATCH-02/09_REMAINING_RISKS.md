# Batch 02 — Remaining Risks and Known Backlog

## 1. Pre-Existing Open Audit Backlog (Preserved Unmodified Beyond Batch 02 Scope)

| ID | Severity | Area | Remaining Limitation / Risk | Recommended Target |
|---|---|---|---|---|
| `F-S4` | Medium | `SqliteSessionIntegrityValidator.cs` | `InspectAsync` validates cursor/segment/record contiguity and `QualityEvent` enums, but does not validate `kind=1` (`SyntheticSample`) truth-table columns or `kind=2` (`RawBytes`) `raw_bytes` bounds checked during `ReadRecordsAsync` | Next storage hardening slice (`OVL-S4`) |
| `F-DG1` | Medium | `CsvImportObservationSource.cs:192-197` | Unparseable or blank timestamps in timed CSV imports increment ticks by `+1` inside the active timed `ClockSegment` instead of flagging uncertainty/missing timestamps cleanly | Next diagnostics slice |
| `F-T1` | Medium | Worktree native test discovery | Fresh Git worktrees omit `firmware/protocol/build/ovl_wire_fixture_producer.exe`, requiring `OVL_NATIVE_PRODUCER_PATH` or a C++ build step before running `Protocol.Tests` / `Adapters.Wire.Tests`; `DesktopReplaySmoke.cs` runs outside `OpenVehicleLab.slnx` | Build/CI developer ergonomics task |
| `F-P1` | Medium | `OVL-017` Publication readiness | Repository lacks chosen `LICENSE` and `THIRD-PARTY-NOTICES` files; full Git history/PR privacy audit pending before any public release | Owner governance (`OVL-017`) |
| `F-FW1` | Medium *(Blocked)* | ESP32-S3 (`sdkconfig.defaults`, `app_main.cpp`) | Formal UART0 runtime stack/heap metrics and full `OVL-006H-B` 12-item physical acceptance record (`COM6` disconnected in earlier isolated desk probe) remain incomplete | Owner hardware checkpoint (`OVL-006H-B` -> `G1`) |
| `F-C1`, `F-DG2`, `F-DG3`, `F-R1`, `F-R2`, `F-FW2`, `F-SEC1` | Low | Core / Diagnostics / Acquisition | `%` vs `pct` unit check, CSV merge key (`Channel`/`Unit`), `C:/...` + punctuation-wrapped VIN redaction, pre-query `ticks` vs post-reply UTC, SQLite quota B-tree margin, `AcquireCommand` `AggregateException` unwrap, bounded `DetectDelimiter` | Backlog polish batch |

---

## 2. Batch 02 Residual Limitations & Operational Assumptions

1. **Cooperative Locking Boundary (`OVL-S3`):** `AtomicLockedJsonFile` relies on `.lock` sibling exclusivity via `FileShare.None`. Non-cooperating external editors opening the target JSON file directly without acquiring `.lock` bypass cross-process serialization.
2. **Legacy Manual Guided Investigations & Legacy History (`OVL-S3` / `OVL-D4` / `F-W4-4`):**
   - Guided investigations saved *before* `F-W4-4` with `null` (`"(none)"`) `SessionId` on manual DTCs won't match the new unified `"(manual-session)"` key unless re-saved.
   - Legacy `VehicleHistoryEntry` rows missing `WorkspaceRoot` remain explicitly flagged `[AMBIGUOUS legacy]` and refused for blind cross-workspace comparison/loading rather than silently guessing.
3. **Session-Level Durability Boundary (`OVL-D1`):** Live preview rows in `AcquisitionMonitor` remain strictly `PreviewOnlyPending` during active recording; per-observation SQLite commit receipts are not implemented until session finalization completes.
4. **Test-Harness Polish (`Agent 1` #2–#7):** Desktop STA fixtures retain `OnExplicitShutdown` host threads for process lifetime; `LocalResearchNoteStore` child-process tests require `OpenVehicleLab.Desktop` to be built alongside `Core.Tests`.
5. **Physical Automotive Safety Gates (`G1`–`G5`):** All Batch 02 verification ran strictly offline (`Gate G0`). Real CAN transceivers, physical OBD-II/UDS adapters, and target vehicle diagnostics remain **unverified and disabled**.
