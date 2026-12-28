# Batch 02 — Cross-Agent Adversarial Review Report

Independent read-only reviews were conducted on integrated commit `80038c4` by two non-author engineers:
- **Agent 5 (`7472b0b5`):** Cross-component architecture, concurrency races, shutdown boundaries (`S3<->D5`, `D1<->D2<->D3`, `D3<->D4`), and audit integrity.
- **Agent 1 (`48024569`):** Verification quality, test flakiness/determinism, `CODE_STYLE.md`, and Gate `G0` offline safety posture.

> **Governance note:** Cross-agent adversarial review is an internal engineering assurance step and does **not** substitute for formal human owner review and approval.

---

## 1. Review Findings & Dispositions (Fixed in `9ddb354`)

| ID | Reviewer | Severity | Summary & Interleaving / Defect | Disposition (`9ddb354`) |
|---|---|---|---|---|
| `F-W4-1` | Agent 5 | **High** | `OnUnloaded` / `OnControllerObservationReceived` race could leave `BoundedUiUpdateCoalescer._flushScheduled = true` after an early-aborted `Dispatcher.BeginInvoke`, permanently wedging live chart flushes upon returning to the tab | **Resolved in `9ddb354`**: `OnUnloaded` now calls `_controller.DetachUi()` *before* `_uiCoalescer.Reset()`, `OnLoaded` resets `_uiCoalescer` prior to attach/resync; verified by `TabUnloadAndReloadDoesNotWedgeCoalescerOrReplaySameUtcSamplesOutOfOrder` |
| `F-W4-2` | Agent 5 | **High** | `ResyncFromControllerSnapshot` used `obs.RelativeTimestampTicks != existing.LastSourceTicks`, causing fast samples sharing `ObservedUtc` to replay out of order on tab reload and fabricate false `HasClockDiscontinuity` flags | **Resolved in `9ddb354`**: Changed condition to `obs.RelativeTimestampTicks > existing.LastSourceTicks.Value`; verified by same STA WPF regression test |
| `F-W4-3` | Agent 5 | **High** | Window shutdown raced with pending comparisons/recurrence/session switches and left header toolbar controls enabled during `_isShuttingDown`, enabling post-close `ShowError` popups | **Resolved in `9ddb354`**: Added `_windowShutdownCts` cancelled in `MainWindow_Closing`, disabled `HeaderToolbarBorder`, guarded all post-`await` continuations & catches with `_disposed / _isClosed / _isShuttingDown` + `_compareGeneration`; verified by `ClosingWindowDuringPendingComparisonCancelsWithoutPostCloseErrorNotification` |
| `F-W4-4` | Agent 5 | **Medium** | Guided investigations saved `SessionId ?? "(manual-session)"` while `RefreshGuidedInvestigationUi` queried `_currentReport.SessionId` (`null` -> `"(none)"`), failing reload for manual DTCs | **Resolved in `9ddb354`**: Unified both save and lookup to `_currentReport.SessionId ?? "(manual-session)"` |
| `F-W4-5` | Agent 5 | **Medium** | `AcquisitionLifecycleController.DisconnectAsync` did not track `_inFlightDisconnectTask`, allowing concurrent `ConnectAsync` or `ShutdownAsync` to race `_session.DisconnectAsync` against `_runner.DisposeAsync` | **Resolved in `9ddb354`**: Added `_inFlightDisconnectTask` guard in `ConnectAsync`/`DisconnectAsync` and awaited active disconnect inside `ShutdownAsync` |
| `F-W4-6` | Agent 5 | **Medium** | Stale intra-generation `Starting`/`Recording` callbacks in `HandleSnapshotOnUi` could revert a terminal `Completed`/`Faulted` UI state | **Resolved in `9ddb354`**: Guarded `HandleSnapshotOnUi` with `if (_uiTerminalGeneration >= snapshot.Generation && snapshot.State != AcquisitionLifecycleState.Idle) return;` |
| `F-W4-7` | Agent 5 | **Medium** | `FaultRecurrenceAnalyzer` counted unique `SessionId` strings (`run1` + `run1` across workspaces = 1 hit), and `RecurrenceBatchRunner` masked all-failed history via fallback count `1 of 1` | **Resolved in `9ddb354`**: Counted distinct `SessionIndex` values in `FaultRecurrenceAnalyzer`, restricted fallback session injection to `seenSessions.Count == 0`, and added regression test |
| `F-W4-8` | Agent 5 | **Low** | `AcqDtcSummaryText` kept `"polling..."` when finishing with 0 DTCs; `r.UserNote.Trim()` risked null deref | **Resolved in `9ddb354`**: Terminal 0-DTC status set cleanly (`"Captured DTCs: none reported."`) and null-safe `r.UserNote?.Trim() ?? string.Empty` *(minor chart caption `"latest 500"` vs `120` documented as Low UI polish)* |
| `A1-M1` | Agent 1 | **Medium** | `WindowAndMonitorLifecycleTests.cs:62` asserted `!closedTcs.Task.IsCompleted` immediately after `window.Close()` even though fast worker completion could hit synchronous fast path | **Resolved in `9ddb354`**: Removed racy intermediate assertion and verified full outcome after `await closedTcs.Task` |

---

## 2. Accepted Residual Low / Test-Infrastructure Items (Tracked in `09_REMAINING_RISKS.md`)

1. **`LocalJsonStorageConcurrencyTests` setup & `waiterStarted` ordering (`Agent 1` #2, #3, #8):** `OneTimeSetUp` compiles temporary worker projects (`dotnet restore`/`build`), and `LocalResearchNoteStore` multi-process tests `Assert.Ignore` if `OpenVehicleLab.Desktop` hasn't been built yet (always passes when full solution is built). Moving `waiterStarted` inside a lock-timeout attempt hook or prebuilt worker assembly is a clean future polish.
2. **STA Dispatcher thread lifecycle (`Agent 1` #4):** The 4 Desktop STA test fixtures create `OnExplicitShutdown` background `Application.Current` / STA host threads without `[OneTimeTearDown]` shutdown; normalizing onto one shared `DesktopWpfHostFixture` will trim per-process thread count cleanly.
3. **Internal vs public Desktop sub-namespace visibility & `ChannelFreshnessTracker` nested `ChannelState` (`Agent 1` #5, #6):** Non-behavioral style cleanup deferred to avoid churning 34 clean files after final verification.
4. **Benchmark isolation caveat (`Agent 1` #7):** `SensorFreshnessPerformanceTests` measures pure coalescer/builder work (`scheduleFlush: null`, not Dispatcher layout); see `07_PERFORMANCE_COMPARISON.md` §2.
