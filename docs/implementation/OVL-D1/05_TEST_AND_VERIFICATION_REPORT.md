# OVL-D1 — Test & Verification Report

- **Task ID:** `OVL-D1`
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`
- **Safety Posture:** Gate `G0` offline synthetic only; no physical serial ports or hardware accessed.

---

## 1. Exact Verification Commands & Observed Results

| # | Command | Mode | Exit | Observed Output |
|---|---|---|---|---|
| 1 | `dotnet restore <repo>\.wt\d1\OpenVehicleLab.slnx --locked-mode` | Unsandboxed | `0` | All 11 solution projects restored cleanly against lock files |
| 2 | `dotnet build <repo>\.wt\d1\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1` | Sandboxed | `0` | `Build succeeded. 0 Warning(s), 0 Error(s)` |
| 3 | `dotnet test <repo>\.wt\d1\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --verbosity normal` | Sandboxed | `0` | `Total tests: 12. Passed: 12, Failed: 0, Skipped: 0` (`DesktopHarnessTests` + 11 `AcquisitionTruthfulnessTests`) |
| 4 | `dotnet test <repo>\.wt\d1\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~CoreDependencyGuardTests --verbosity normal` | Sandboxed | `0` | `Total tests: 7. Passed: 7, Failed: 0, Skipped: 0` |
| 5 | `dotnet run --file <repo>\.wt\d1\tests\DesktopReplaySmoke.cs -c Release` | Unsandboxed | `0` | `Desktop replay + simulator smoke passed.` (including PNG renders at `1360x860` and `1020x680` and captured session handoff to `ReplayMonitor`) |

---

## 2. Scenario Coverage Matrix (`AcquisitionTruthfulnessTests`)

| Required Scenario | Unit Test Coverage (`AcquisitionTruthfulnessTracker`) | STA WPF Coverage (`AcquisitionMonitor`) |
|---|---|---|
| 1. Successful recording | `TrackerSuccessfulRecordingRequiresRealDbAndNeverClaimsPerObservationReceipt` | `StaWpfSuccessfulRecordingUpdatesTruthfulBannersAndEnablesNavigationWithRealDb` |
| 2. Failed recording (exception / fault) | `TrackerFailedRecordingWithoutDbDisablesNavigationAndReportsFault` | `StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection` |
| 3. Unconfirmed persistence (`FinalizationConfirmed == false`) | `TrackerUnconfirmedPersistenceEvenWhenFileExistsOnDiskDisablesTerminalNavigation` | `StaWpfFinalizationErrorLeavesPersistenceUnconfirmedAndNavigationDisabled` |
| 4. Incomplete recording (`FinalizationConfirmed == true`, `Completeness == Incomplete`) | `TrackerConfirmedIncompleteRecordingAllowsConservativeNavigationOnlyWhenDbExists` | `StaWpfIncompleteRecordingEmptyAcquisitionAndDeterministicCancellation` |
| 5. Preview without committed observation | `TrackerPreviewWithoutCommittedObservationsFlagsDiscrepancy` | `StaWpfPreviewWithoutCommittedObservationsAndShorterCommittedPrefixReportDiscrepancyHonestly` (Case A) |
| 6. Shorter committed prefix | `TrackerConfirmedIncompleteRecordingAllowsConservativeNavigationOnlyWhenDbExists` | `StaWpfPreviewWithoutCommittedObservationsAndShorterCommittedPrefixReportDiscrepancyHonestly` (Case B) |
| 7. Sensor selection after terminal failure preserves status | Covered by tracker snapshot immutability | `StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection` |
| 8. Navigation availability after failure (no DB vs existing incomplete DB vs nonexistent DB) | `TrackerFailedRecordingWithoutDbDisablesNavigationAndReportsFault`, `TrackerConfirmedIncompleteRecordingAllowsConservativeNavigationOnlyWhenDbExists`, `TrackerUnconfirmedPersistenceEvenWhenFileExistsOnDiskDisablesTerminalNavigation` | `StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection`, `StaWpfFinalizationErrorLeavesPersistenceUnconfirmedAndNavigationDisabled`, `StaWpfPreviewWithoutCommittedObservationsAndShorterCommittedPrefixReportDiscrepancyHonestly` |
| 9. Empty acquisition (0 observations) | `TrackerEmptyAcquisitionCancellationAndFinalizationErrorAreRepresentedTruthfully` | `StaWpfIncompleteRecordingEmptyAcquisitionAndDeterministicCancellation` |
| 10. Cancellation | `TrackerEmptyAcquisitionCancellationAndFinalizationErrorAreRepresentedTruthfully` | `StaWpfIncompleteRecordingEmptyAcquisitionAndDeterministicCancellation` |
| 11. Finalisation errors | `TrackerEmptyAcquisitionCancellationAndFinalizationErrorAreRepresentedTruthfully` | `StaWpfFinalizationErrorLeavesPersistenceUnconfirmedAndNavigationDisabled` |

---

## 3. Unrun Checks

- Physical hardware / serial port acquisition tests remain prohibited until physical safety gates `G1`–`G5` are approved.
- Full solution `dotnet test OpenVehicleLab.slnx` was not run as a single command in this isolated worktree (C++ native producer binary is outside this worktree); `OpenVehicleLab.Desktop.Tests`, `CoreDependencyGuardTests`, and `DesktopReplaySmoke.cs` were executed in full.
