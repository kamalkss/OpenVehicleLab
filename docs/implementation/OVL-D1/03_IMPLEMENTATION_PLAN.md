# OVL-D1 — Implementation Plan

- **Task ID:** `OVL-D1`
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`

---

## Step-by-Step Execution Plan

1. **Baseline Verification**
   - Verify isolated worktree (`<repo>\.wt\d1`), branch `fix/ovl-d1-acquisition-truthfulness`, base commit `1fe8a88`.
   - Run `dotnet restore --locked-mode` and baseline Release build (`0` warnings, `0` errors).
2. **Create `OpenVehicleLab.Desktop.Acquisition` Contracts (One Type Per File)**
   - `AcquisitionSourceKind.cs`
   - `AcquisitionPersistenceState.cs`
   - `AcquisitionNavigationEligibility.cs`
   - `AcquisitionStatusSnapshot.cs`
   - `AcquisitionTruthfulnessTracker.cs`
3. **Update `AcquisitionMonitor.xaml` & `AcquisitionMonitor.xaml.cs`**
   - Add `AcqFinalizationText` and `AcqPersistenceText` inside the top Slate instrument card while preserving all existing `x:Name` controls.
   - Wire `AcquisitionTruthfulnessTracker` into `ConnectSimulatorAsync`, `StartRecordingAsync`, `HandleLiveObservation`, `StopRecordingAsync`, `DisconnectSimulatorAsync`, `OnSessionStateChanged`, and `OnRecordingCompleted` without modifying D3 background task/cancellation/disposal ownership.
   - Isolate `UpdateSelectedChannelDisplay()` so it updates only selected-channel measurement/quality/chart UI without overwriting finalization/persistence banners or navigation buttons.
   - Expose internal test seams (`TransportFactory`, `SessionStoreFactory`, `ActiveRecordingTask`, `StatusChanged`) and public `CurrentStatus`.
4. **Author Comprehensive Unit & STA WPF Integration Tests**
   - Implement `tests/OpenVehicleLab.Desktop.Tests/Acquisition/AcquisitionTruthfulnessTests.cs` covering all 11 required scenarios with zero arbitrary sleeps.
5. **Full Verification & Documentation**
   - Run solution build, `OpenVehicleLab.Desktop.Tests`, `CoreDependencyGuardTests`, and `DesktopReplaySmoke.cs`.
   - Author `docs/implementation/OVL-D1/00..11` and commit cleanly on `fix/ovl-d1-acquisition-truthfulness`.
