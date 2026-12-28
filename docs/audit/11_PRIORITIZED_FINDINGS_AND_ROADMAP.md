# 11 · Prioritized Findings and Remediation Roadmap

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` / PR #34 merged onto `418c8d2`). Historical baselines [05 · Evidence storage and replay](05_EVIDENCE_STORAGE_AND_REPLAY.md) and [06 · Desktop and user experience](06_DESKTOP_AND_USER_EXPERIENCE.md) remain preserved intact against `418c8d2`.

## Master findings register (at `ea73ebd`)

| ID | Severity | Confidence | Disposition at `ea73ebd` | Area & primary location | Summary |
|---|---|---|---|---|---|
| `F-S1` | High | High | **`Resolved`** *(PR #34 / `OVL-S1`)* | Storage (`SqliteSessionIntegrityValidator.cs`) | Strict `InspectAsync` now reconciles cursor, records, clocks, quality & lifecycle parity with `ReplayEngine` |
| `F-S2` | High | High | **`Resolved` (preflight)** *(PR #34 / `OVL-S1`)* | Storage (`SqliteSessionStore.RecoverAsync:249-286`) | Strictly read-only `Mode=ReadOnly` preflight rejects unsupported/corrupt DBs without mutating bytes |
| **`F-A1`** | **High** | High | **`Confirmed by source`** | Desktop (`DesktopSessionService.cs:27`, `MainWindow.xaml.cs:147-159`) | Workspace enumeration & file picker look for `session.sqlite` instead of `session.ovl.sqlite`, leaving `Open Workspace` and `SessionSelector` broken |
| `F-D1` | High | High | `Confirmed by source` | Desktop (`AcquisitionMonitor.xaml.cs:491-515`) | Sample display overwrites terminal completion/error status with `"Durably confirmed"` / `"recording to SQLite"` and enables post-failure links |
| `F-D3` | High | Medium | `Suspected` | Desktop (`MainWindow.xaml.cs:79-91`, `AcquisitionMonitor.xaml.cs:45,538-551`) | Synchronous `Dispose()` on `Closed` + `Unloaded` stop/cleanup without awaited close barrier |
| `F-D4` | High | High | `Confirmed by source` | Desktop (`MainWindow.xaml.cs:1638-1969`, `LocalVehicleHistoryStore.cs:66`) | Duplicate session IDs across workspaces collapse; `CompareSessionSelector_Changed` is a no-op; failed open leaves stale report |
| `F-S3` | Medium | High | `Confirmed by source` | Sidecars (`LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, `LocalResearchNoteStore`) | Unlocked whole-file JSON read-modify-write via fixed `.tmp` loses concurrent edits; unbounded `ReadAllText` |
| **`F-S4`** | **Medium** | High | **`Confirmed by source`** | Storage (`SqliteSessionIntegrityValidator.cs:324-603`) | Residual parity gap: `InspectAsync` does not validate `kind=1` (`SyntheticSample`) truth-table or `kind=2` (`RawBytes`) blob bounds checked by `ReadRecordsAsync` |
| `F-D2` | Medium | High | `Confirmed by source` | Desktop (`AcquisitionMonitor.xaml.cs:307,393-405,555-562`) | Global `_lastAnyReadingUtc` refreshes selected channel age from unrelated PIDs; empty filter retains stale detail |
| `F-D5` | Medium | High | `Confirmed by source` | Desktop (`MainWindow.xaml.cs:1207,1223,1621`) | Unhandled exceptions from `SaveNote`, `DeleteNote`, and initial `LoadForVehicle` escape UI handlers |
| **`F-DG1`** | **Medium** | High | **`Confirmed by source`** | Diagnostics (`CsvImportObservationSource.cs:192-197`) | Unparseable/blank timestamp cells in timed CSVs synthesize `+1` tick inside active `1 MHz`/`1 kHz` `ClockSegment` |
| **`F-T1`** | **Medium** | High | **`Confirmed by execution`** | Testing (`GoldenVectorAndNativeInteropTests`, `WireDurableRecordingIntegrationTests`) | Clean-worktree `dotnet test` fails 3 native-interop tests without prebuilt `firmware/protocol/build`; `DesktopReplaySmoke.cs` unintegrated |
| **`F-FW1`** | **Medium** | High | **`Blocked` / `Confirmed by source`** | Firmware (`sdkconfig.defaults:2`, `app_main.cpp:21,172`) | Unverified `16 MB` flash/PSRAM config and `400 ms` USB CDC write-stall latch pending `OVL-006H-B` checkpoint |
| **`F-P1`** | **Medium** | High | **`Confirmed by source`** | Publication / Docs (`ARCHITECTURE.md:5`, `ROADMAP.md:3-4`) | Missing `LICENSE` / `THIRD-PARTY-NOTICES` (`OVL-017`) and stale `"Product v0.1 is unimplemented"` / pre-merge `OVL-S1` text |
| `F-C1` | Low | High | `Confirmed by source` | Core (`SampleMeasurement.cs:23` vs `ObdPidCatalog.cs`) | `SampleMeasurement` rejects `"%"`, splitting CSV (`"pct"`) from OBD/UDS (`"%"`) units |
| `F-DG2` | Low | High | `Confirmed by source` | Diagnostics (`DiagnosticSensorCatalogBuilder.cs:229`) | CSV `ImportedMeasurements` merged by `SignalId` alone without checking `Channel`/`Unit` |
| `F-DG3` | Low | High | `Confirmed by source` | Diagnostics (`DiagnosticResearchLinkBuilder.cs:153-209`) | Redaction skips `C:/...` forward-slash paths and punctuation-wrapped VIN tokens |
| `F-R1` | Low | High | `Confirmed by source` | Acquisition (`ElmObservationSource.cs:138,153,169-203`) | Monotonic `ticks` sampled pre-query while `ObservedUtc` sampled post-reply |
| `F-R2` | Low | High | `Confirmed by source` | Storage (`DedicatedSqliteSessionWriter.cs:556-590`) | Logical quota omits `ClockSegment` strings, `-shm`, and SQLite B-tree/index overhead |
| `F-FW2` | Low | High | `Confirmed by source` | CLI (`AcquireCommand.cs:191-195`) | `AggregateException` handler logs outer wrapper message without inner exception details |
| `F-SEC1` | Low | High | `Confirmed by source` | Diagnostics (`CsvPreviewResult.cs:181`) | `DetectDelimiter` calls unbounded `ReadLine()` up to `32 MiB` before `CsvStreamReader` |

## Prioritized remediation roadmap

1. **Wave 1 (Next immediate software reliability slice — `OVL-S3`):**
   * Fix `F-S3` across `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, and `LocalResearchNoteStore` (cross-process exclusive lock file, unique temp filenames, bounded read size before deserialization, concurrent multi-process tests).
   * Fix `F-S4` (`InspectAsync` aggregate validation of `kind=1` and `kind=2` payload columns) with `InspectionThroughputBenchmarkTests` verification.
2. **Wave 2 (Desktop correctness & lifecycle hardening — `OVL-D1`–`OVL-D5` + `F-A1`):**
   * Fix `F-A1` first or alongside `D4` (`DesktopSessionService.ListSessionIds` and `MainWindow.OpenDatabaseButton_Click` using `WorkspacePaths.DatabaseFileName = "session.ovl.sqlite"`).
   * Remediate `F-D1`, `F-D2`, `F-D3`, `F-D4`, `F-D5` as scoped in [06_DESKTOP_AND_USER_EXPERIENCE.md](06_DESKTOP_AND_USER_EXPERIENCE.md) and add an automated Desktop test project covering `DesktopSessionService` and `LocalResearchNoteStore`.
3. **Wave 3 (Core/Diagnostics/Testing polish — offline `G0`):**
   * Fix `F-DG1` (timed CSV missing-timestamp segment isolation), `F-DG3` (redaction), `F-SEC1` (bounded `DetectDelimiter`), `F-R1`, `F-R2`, `F-FW2`, `F-T1` (unified local test script), and `F-P1` doc sync (`ARCHITECTURE.md` / `ROADMAP.md`).
4. **Gated Hardware & Publication Tracks (Require explicit owner authorization):**
   * `OVL-006H-B` 12-item physical ESP32-S3 checkpoint (`F-FW1`) -> physical USB verification -> Gate `G1` (`OVL-007`).
   * Commercial STN/OBDLink EX bench checkpoint -> Gate `G3` (`OVL-011`).
   * UK 2011 Lexus IS250 (`4GR-FSE`) applicability & real captures outside Git -> Gate `G4` (`OVL-014`).
   * `OVL-017` public release review (`LICENSE`, `THIRD-PARTY-NOTICES`, full Git history privacy audit).

---

## Post-Batch-02 Integrated Disposition Addendum (`integration/ovl-batch-02-reliability` @ `9ddb354`)

| Finding / Defect | Integrated Status (`9ddb354`) | Batch-02 Resolution & Evidence |
|---|---|---|
| `F-S1`, `F-S2` (preflight), `OVL-S1` `V1`, `F-T1` (`pwsh` sandbox fail) | **Integrated / Software verified — awaiting owner acceptance** | PR #34 merged on `main` (`ea73ebd`), verified `b76b4f4` + Finding `V1` FR-6 ordering fixed (`fe89897`); `TestProcessRunnerTests` replaced `pwsh` with deterministic `.NET` child (`146/146` `Core.Tests`, `137/137` `Storage.Tests`). |
| `F-S3` | **Integrated / Software verified — awaiting owner acceptance** | `AtomicLockedJsonFile` persistent `.lock` + bounded stream reads + unique staging atomic move (`3681408`); 21 multi-thread & multi-process concurrency tests + benchmark (`0` lost updates). |
| `F-A1` | **Integrated / Software verified — awaiting owner acceptance** | `DesktopSessionService` + `MainWindow.OpenDatabaseButton_Click` fixed to use `WorkspacePaths.DatabaseFileName` (`"session.ovl.sqlite"`). |
| `F-D1` | **Integrated / Software verified — awaiting owner acceptance** | `AcquisitionTruthfulnessTracker` separates lifecycle, finalization, session persistence, quality, and disk-verified navigation (`ecdd3a8`); 11 tests. |
| `F-D3` | **Integrated / Software verified — awaiting owner acceptance** | `AcquisitionLifecycleController` 10-state window-owned FSM, tab attach/detach, non-blocking async `Closing` shutdown barrier (`8911151`, `afda4e4`, `9ddb354`); 23 tests. |
| `F-D2` | **Integrated / Software verified — awaiting owner acceptance** | Per-`(Operation, ResponderEcu)` `ChannelFreshnessTracker`, gap-preserving `LiveChannelChartBuilder`, `BoundedUiUpdateCoalescer`, empty-filter clear (`5743492`, `9ddb354`); 22 tests + burst benchmark. |
| `F-D4` | **Integrated / Software verified — awaiting owner acceptance** | Workspace-qualified `SessionReference`, `SessionWorkspaceResolver`, atomic `SessionSwitchCoordinator`, `SessionComparisonSelectionState`, `RecurrenceBatchRunner`, `FaultRecurrenceAnalyzer` session-index fix (`4c00109`, `9ddb354`); 16 tests. |
| `F-D5` | **Integrated / Software verified — awaiting owner acceptance** | `DesktopContextStorageCoordinator` wraps notes/history/guided loads/saves/deletes cleanly with form retention & damaged-file preservation (`1a3aa32`, `9ddb354`); 8 tests. |
| `F-W4-1`–`F-W4-8` | **Integrated / Software verified — awaiting owner acceptance** | Remediated in `9ddb354` after Wave 4 cross-agent adversarial review by Agents 5 & 1. |
| `F-S4`, `F-DG1`, `F-T1` (native C++ auto-build), `F-P1` (`OVL-017`), `F-C1`, `F-DG2`, `F-DG3`, `F-R1`, `F-R2`, `F-FW2`, `F-SEC1` | **Open backlog (`ea73ebd` -> next batch)** | Untouched by Batch 02 scope; see [`docs/implementation/BATCH-02/09_REMAINING_RISKS.md`](../implementation/BATCH-02/09_REMAINING_RISKS.md). |
| `F-FW1` and physical acquisition (`G1`–`G5`) | **Blocked** | Physical gates `G1`–`G5` remain unpassed; no vehicle/CAN TX authorized. |
