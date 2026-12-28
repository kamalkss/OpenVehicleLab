# OVL-D3 — Test and Verification Report (Wave 1 + Wave 2A)

- **Task ID:** `OVL-D3` (Wave 1 + Wave 2A)
- **Branch:** `fix/ovl-d3-application-lifecycle`
- **Base Commit (Wave 2A):** `877dcd6`

---

## 1. Executed Commands & Observed Results

### Locked-Mode Restore
```powershell
dotnet restore <repo>\.wt\d3\OpenVehicleLab.slnx --locked-mode
```
- **Exit Code:** `0`
- **Result:** All projects in `OpenVehicleLab.slnx` up-to-date / restored cleanly in locked mode.

### Full Solution Release Build
```powershell
dotnet build <repo>\.wt\d3\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
```
- **Exit Code:** `0`
- **Result:** `Build succeeded. 0 Warning(s), 0 Error(s)` (`Time Elapsed 00:00:07.29`).

### `OpenVehicleLab.Desktop.Tests` Execution (Full Suite)
```powershell
dotnet test <repo>\.wt\d3\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --logger "console;verbosity=detailed"
```
- **Exit Code:** `0`
- **Result:** `Test Run Successful. Total tests: 34, Passed: 34, Failed: 0, Skipped: 0` (`Total time: 5.0247 Seconds`):
  - `DesktopHarnessTests` (`1/1`):
    - `DesktopAssemblyAndWpfTypesAreAvailable` — Passed
  - `AcquisitionTruthfulnessTests` (`11/11` — all `OVL-D1` tests preserved):
    - `TrackerSuccessfulRecordingRequiresRealDbAndNeverClaimsPerObservationReceipt` — Passed
    - `TrackerFailedRecordingWithoutDbDisablesNavigationAndReportsFault` — Passed
    - `TrackerUnconfirmedPersistenceEvenWhenFileExistsOnDiskDisablesTerminalNavigation` — Passed
    - `TrackerConfirmedIncompleteRecordingAllowsConservativeNavigationOnlyWhenDbExists` — Passed
    - `TrackerPreviewWithoutCommittedObservationsFlagsDiscrepancy` — Passed
    - `TrackerEmptyAcquisitionCancellationAndFinalizationErrorAreRepresentedTruthfully` — Passed
    - `StaWpfSuccessfulRecordingUpdatesTruthfulBannersAndEnablesNavigationWithRealDb` — Passed
    - `StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection` — Passed
    - `StaWpfFinalizationErrorLeavesPersistenceUnconfirmedAndNavigationDisabled` — Passed
    - `StaWpfPreviewWithoutCommittedObservationsAndShorterCommittedPrefixReportDiscrepancyHonestly` — Passed
    - `StaWpfIncompleteRecordingEmptyAcquisitionAndDeterministicCancellation` — Passed
  - `AcquisitionLifecycleControllerTests` (`15/15`):
    - `ShutdownWhileConnectingCancelsConnectAndCompletesWithinBudget` — Passed
    - `ShutdownWhileStartingCancelsStartupAndCompletesWithinBudget` — Passed
    - `ShutdownDuringRecordingStopsDrainsFinalizesAndDisposesCleanly` — Passed
    - `ShutdownDuringFinalizingWaitsForFinalizationWithinBudgetBeforeDisposing` — Passed
    - `RepeatedAndConcurrentStopRequestsAreIdempotentAndShareInFlightStop` — Passed
    - `DetachUiDuringRecordingDoesNotStopActiveRecordingAndSuppressesUiCallbacks` — Passed
    - `AttachUiAfterDetachedRecordingProgressResyncsSnapshotAndResumesLiveEvents` — Passed
    - `LateCallbacksFromSupersededOrDisposedGenerationAreSuppressed` — Passed
    - `BackgroundWorkerFailureTransitionsToFaultedWithoutUnobservedException` — Passed
    - `CancellationDuringShutdownHandlesWorkerCancellationAndCallerWaitCancellation` — Passed
    - `ShutdownTimeoutWithNonCooperativeWorkerReturnsRequiresRecoveryInspectionAndObservesLateFault` — Passed
    - `DisposeAsyncIsIdempotentAndRejectsPostDisposalOperations` — Passed
    - `RepeatedStartStopCyclesAcrossGenerationsIncrementGenerationAndIsolateSessionState` — Passed
    - `OverlappingConnectOrStartRequestsAreRejected` — Passed
    - `ElmAcquisitionSessionRunnerConnectsRecordsAndFinalizesOfflineSqliteSession` — Passed
  - `WindowAndMonitorLifecycleTests` (`7/7` — all `[Apartment(ApartmentState.STA)]` WPF integration tests):
    - `ClosingMainWindowDuringActiveRecordingCancelsDrainsFinalizesAndClosesWithoutDeadlock` — Passed (`742 ms`)
    - `TabSwitchUnloadAndReloadDuringRecordingKeepsRecordingRunningAndResyncsCompletedState` — Passed (`257 ms`)
    - `TabSwitchUnloadAndReloadMidRecordingResumesLiveUpdatesAndTimer` — Passed (`228 ms`)
    - `ClosingMainWindowDuringConnectingCancelsConnectAndClosesCleanly` — Passed (`161 ms`)
    - `ClosingMainWindowDuringStartingCancelsStartupAndClosesCleanly` — Passed (`184 ms`)
    - `ClosingMainWindowOnShutdownTimeoutSurfacesRecoveryWarningAndIgnoresLateCallbacks` — Passed (`247 ms`)
    - `UsingMainWindowDisposeIsSynchronousSafe` — Passed (`71 ms`)

### Isolated `WindowAndMonitorLifecycleTests` Execution
```powershell
dotnet test <repo>\.wt\d3\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~WindowAndMonitorLifecycleTests
```
- **Exit Code:** `0`
- **Result:** `Passed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7, Duration: 2 s`

### `DesktopReplaySmoke.cs` End-to-End WPF Smoke Test
```powershell
dotnet run --file <repo>\.wt\d3\tests\DesktopReplaySmoke.cs -c Release
```
- **Exit Code:** `0`
- **Result:** `Desktop replay + simulator smoke passed.`

### `CoreDependencyGuardTests` Verification
```powershell
dotnet test <repo>\.wt\d3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~CoreDependencyGuardTests
```
- **Exit Code:** `0`
- **Result:** `Passed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7, Duration: 3 s`

---

## 2. Negative & Invariant Coverage Summary

- **No arbitrary sleep synchronization:** All tests in `AcquisitionLifecycleControllerTests` and `WindowAndMonitorLifecycleTests` coordinate deterministically via `TaskCompletionSource`, `DispatcherFrame`, `CancellationTokenRegistration`, and `ManualResetEventSlim`.
- **Gate G0 offline-only:** All tests and smoke runs use offline `ControlledElmTransport`, `BlockingConnectTransport`, `SyntheticElmTranscriptScenario`, and temp workspaces.
