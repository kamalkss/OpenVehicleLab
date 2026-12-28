# Batch 02 — Integration Report

All branches were integrated cleanly onto `integration/ovl-batch-02-reliability` in dependency order with **zero Git merge conflicts**.

## 1. Chronological Merge Sequence

| Step | Merge Commit | Source Branch (Tip SHA) | Scope Integrated | Conflicts |
|---|---|---|---|---|
| 0 | `1fe8a88` | *(Integration scaffold)* | `OpenVehicleLab.Desktop.Tests` harness + `DesktopHarnessTests` + Batch 02 manifest | N/A |
| 1 | `fbcb296` | `fix/ovl-s1-verification` (`b76b4f4`) | `TestProcessRunnerTests` deterministic .NET child + `OVL-S1` doc reconciliation | None |
| 2 | `c9758bf` | `fix/ovl-s3-concurrent-context-storage` (`3681408`) | `AtomicLockedJsonFile` + locked/bounded history, guided investigation, and notes stores | None |
| 3 | `c9ae540` | `fix/ovl-d1-acquisition-truthfulness` (`ecdd3a8`) | `AcquisitionTruthfulnessTracker` + `AcquisitionMonitor` status separation & navigation gating | None |
| 4 | `b58f231` | `fix/ovl-d3-application-lifecycle` (`51e2ee8`) | `AcquisitionLifecycleController` 10-state FSM foundation & 15 unit tests | None |
| 5 | `c2df8d8` | `audit/ovl-comprehensive-engineering` (`9444f6c`) | Comprehensive repo audit (`docs/audit/00`–`04`, `07`–`11`) preserving `05_*` & `06_*` | None |
| 6 | `b2f69cc` | `fix/ovl-s1-verification` (`fe89897`) | Agent 1 Finding `V1` FR-6 fix in `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` + tests | None |
| 7 | `d57aa20` | `fix/ovl-d3-application-lifecycle` (`8911151`) | Wave 2A UI wiring (`AcquisitionMonitor` + `MainWindow` async shutdown barrier) | None |
| 8 | `afda4e4` | *(Integration fix)* | Non-blocking `MainTabs_SelectionChanged` tab switching during recording + STA WPF test | N/A |
| 9 | `805b501` | `fix/ovl-d2-sensor-freshness` (`5743492`) | Wave 2A+2B `ChannelFreshnessTracker`, multi-ECU traces, `BoundedUiUpdateCoalescer`, UI wiring | None |
| 10 | `bc0bad6` | `fix/ovl-d4-session-identity` (`4c00109`) | Wave 2A+2B `F-A1` fix, `SessionSwitchCoordinator`, comparison invalidation, `MainWindow` wiring | None |
| 11 | `80038c4` | `fix/ovl-d5-recoverable-context-errors` (`1a3aa32`) | Wave 2C `DesktopContextStorageCoordinator` wrapping all notes/history/guided callers | None |
| 12 | `9ddb354` | *(Wave 4 review remediation)* | Cross-agent review fixes (`F-W4-1`–`F-W4-8`) + regression tests across D1–D5/Core | N/A |

## 2. Semantic Integration Verification Highlights

- **Cross-wave `AcquisitionMonitor` composition (`D1` + `D3` + `D2` + `F-W4-1`/`F-W4-2`/`F-W4-6`):** Wave 4 review caught an `OnUnloaded` / `OnControllerObservationReceived` race (`F-W4-1`), a same-UTC out-of-order replay bug in `ResyncFromControllerSnapshot` (`F-W4-2`), and stale intra-generation non-terminal UI reversion (`F-W4-6`). All three were fixed in `9ddb354` and verified via STA WPF tab-unload/reload regression tests.
- **Cross-wave `MainWindow` composition (`D3` + `D4` + `D5` + `F-W4-3`/`F-W4-4`):** Added window-lifetime `_windowShutdownCts` cancellation, toolbar disabling during `_isShuttingDown`, post-`await` closure guards on comparison/recurrence/session switches (`F-W4-3`), and unified manual session lookup key `"(manual-session)"` (`F-W4-4`).
- **Cross-workspace recurrence (`D4` + `Core` `F-W4-7`):** Updated `FaultRecurrenceAnalyzer` to count distinct `SessionIndex` values rather than colliding on identical `SessionId` strings across different workspaces, and prevented fallback current-session masking when history loads fail.
