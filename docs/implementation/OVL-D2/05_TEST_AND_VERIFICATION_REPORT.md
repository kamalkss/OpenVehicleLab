# OVL-D2 — Test & Verification Report (Wave 2A + Wave 2B)

- **Task ID:** `OVL-D2`
- **Branch:** `fix/ovl-d2-sensor-freshness`
- **Safety Posture:** Gate `G0` offline synthetic only; no physical serial ports or hardware accessed.

---

## 1. Exact Verification Commands & Observed Results (Wave 2B Final)

| # | Command | Mode | Exit | Observed Output |
|---|---|---|---|---|
| 1 | `dotnet restore <repo>\.wt\d2\OpenVehicleLab.slnx --locked-mode` | Unsandboxed | `0` | All projects up-to-date / restored against lock files |
| 2 | `dotnet build <repo>\.wt\d2\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1` | Sandboxed | `0` | `Build succeeded. 0 Warning(s), 0 Error(s)` |
| 3 | `dotnet test <repo>\.wt\d2\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --verbosity normal` | Sandboxed | `0` | `Total tests: 56. Passed: 56, Failed: 0, Skipped: 0` (11 `OVL-D1` + 20 `SensorFreshnessAndIdentityTests` + 1 `SensorFreshnessPerformanceTests` + 1 `DesktopHarnessTests` + 23 `OVL-D3` controller/MainWindow tests) |
| 4 | `dotnet run --file <repo>\.wt\d2\tests\DesktopReplaySmoke.cs -c Release` | Unsandboxed | `0` | `Desktop replay + simulator smoke passed.` |
| 5 | `dotnet test <repo>\.wt\d2\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~CoreDependencyGuardTests --verbosity normal` | Sandboxed | `0` | `Total tests: 7. Passed: 7, Failed: 0, Skipped: 0` |
| 6 | `dotnet test <repo>\.wt\d2\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~SensorFreshnessPerformanceTests --logger "console;verbosity=detailed"` (Wave 2A benchmark run) | Sandboxed | `0` | `Total tests: 1. Passed: 1, Failed: 0, Skipped: 0` (recorded in `07_PERFORMANCE_REPORT.md`) |

---

## 2. Scenario Coverage Matrix (`SensorFreshnessAndIdentityTests`, 20 Tests)

### Wave 2A Unit & Foundation Tests (15 Tests)
| # | Required Scenario | Test Method |
|---|---|---|
| 1 | Two sensors with different frequencies | `TwoSensorsWithDifferentFrequenciesIsolatePerChannelAgeAndKeepSeparateGlobalHeartbeat` |
| 2 | Multiple ECUs responding to one operation | `MultipleEcusRespondingToSameOperationProduceSeparateKeysAndSeparateTraces` |
| 3 | Anonymous responders (`null`/`""`) | `AnonymousRespondersNormalizeToExplicitUnknownResponderAndStayIsolatedFromNamedEcus` |
| 4 | Invalid readings | `InvalidReadingsPreserveInvalidValidityAndNeverCoerceToZero` |
| 5 | Unsupported readings | `UnsupportedReadingsPreserveUnsupportedOutcomeAndNeverCoerceToZero` |
| 6 | Valid numeric zero (`0`) | `ValidNumericZeroIsPreservedCleanlyInSnapshotAndChart` |
| 7 | Missing observations (`NoResponse`/`Timeout`) | `MissingObservationsNoResponseAndTimeoutPreserveDistinctionAndBreakChartRuns` |
| 8 | Empty search / null selection | `EmptySearchFilterAndNullSelectionClearStaleDetailAndChart` |
| 9 | Sensor switching | `SensorSwitchingShowsExactSelectedChannelEcuDetailsAndIndependentAge` |
| 10 | Acquisition restart | `AcquisitionRestartClearsPriorHistoriesAgesErrorsAndIsolatesContext` |
| 11 | Clock discontinuities | `ClockDiscontinuitiesAreFlaggedAndChartRunsSplitCleanlyWithoutInterpolation` |
| 12 | Stale data after stopping | `StoppedAcquisitionMarksSampledChannelsStaleAndCapsRollingWindowAt120` |
| 13 | Bursty acquisition coalescing & SQLite safety | `BurstyAcquisitionCoalescedWithoutUnboundedPendingGrowthAndPreservesSqliteRecording` |
| 14 | Bounded dispatcher work | `BoundedDispatcherWorkVerifiedDeterministically` |
| 15 | Chart identity & D1 compatibility | `ChartIdentityAndD1TruthfulnessCompatibilityIncludingStaWpfRender` |

### Wave 2B STA WPF `AcquisitionMonitor` Integration Tests (5 Tests)
| # | Required Scenario | Test Method | Verified Behaviour |
|---|---|---|---|
| 16 | Two-channel independent age in `AcquisitionMonitor` | `StaWpfTwoChannelsIsolatePerChannelAgeAndSeparateHeartbeat` | RPM (`7E8`, `t=0s`) shows `STALE (5.0 s)` while Coolant (`7E8`, `t=4s`) shows `STALE (1.0 s)` and `AcqHeartbeatText` shows `Stream heartbeat: 1.0 s` |
| 17 | Empty search clearing stale detail | `StaWpfEmptySearchFilterClearsStaleReadingAgeQualityAndChart` | Zero-match search clears `AcqChannelName`, `AcqReading`, `AcqAgeText`, `AcqQualityText`, and `AcqPlot` while keeping `AcqFinalizationText`, `AcqPersistenceText`, and `OpenSessionButton` intact |
| 18 | Multi-ECU responder separation in `AcquisitionMonitor` | `StaWpfMultiEcuRespondersSeparateChannelRowsAndNeverMergeTraces` | `7E8` (`1125 rpm`) and `7E9` (`2125 rpm`) create separate channel rows and separate `LiveChannelChartBuilder` traces; anonymous `NO DATA` stays `(unknown ECU)` |
| 19 | Restart clearing prior state in `AcquisitionMonitor` | `StaWpfRestartAcquisitionClearsPriorChannelsAgesAndDynamicEcuRows` | Starting run 2 wipes dynamic `[7E9]` row, resets `FreshnessTracker`, clears `AcqReading` to `"Waiting for reply..."`, and resets `AcqAgeText`/`AcqHeartbeatText` to `-` |
| 20 | D1 + D2 + D3 coexistence (unload/reload mid-recording) | `StaWpfCoexistenceWithD1TruthfulnessAndD3TabUnloadReloadResync` | Tab unload detaches UI without stopping recording; reload after completion resyncs D1 banners, D2 per-channel snapshot (`2` samples, `STALE: 1000 rpm`), and navigation eligibility |

---

## 3. Unrun Checks

- Physical serial port / adapter acquisition tests remain prohibited under Gate `G0` until physical gates `G1`–`G5` are approved.
