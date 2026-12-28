# OVL-D3 — Implementation Plan (Wave 1 Foundation)

- **Task ID:** `OVL-D3` (Wave 1)
- **Branch:** `fix/ovl-d3-application-lifecycle`

---

## Ordered Engineering Steps

### Step 1 — Inspect Existing Desktop & Core Contracts
- **What:** Read `ElmAcquisitionSession.cs`, `ElmAcquisitionState.cs`, `ElmObservationSource.cs`, `RecordingCoordinator.cs`, `AcquisitionMonitor.xaml.cs`, `MainWindow.xaml.cs`, and `CODE_STYLE.md`.
- **Completion Criteria:** Exact method signatures, lock behavior (`_transportLock`), and `Unloaded`/`Dispose` defects confirmed in source.

### Step 2 — Implement Lifecycle Contracts & State Machine (`OpenVehicleLab.Desktop.Lifecycle`)
- **New files (strictly one primary type per file):**
  1. `AcquisitionLifecycleState.cs`
  2. `AcquisitionShutdownOutcome.cs`
  3. `AcquisitionLifecycleSnapshot.cs`
  4. `IAcquisitionSessionRunner.cs`
  5. `ElmAcquisitionSessionRunner.cs`
  6. `AcquisitionLifecycleController.cs`
- **Excluded in Wave 1:** `AcquisitionMonitor.xaml*`, `MainWindow.xaml*`, `.csproj`, `.slnx`, `docs/audit/`.

### Step 3 — Implement Deterministic Lifecycle Test Suite
- **New file:** `tests/OpenVehicleLab.Desktop.Tests/Lifecycle/AcquisitionLifecycleControllerTests.cs`
- **Coverage:** All 13 required deterministic lifecycle/shutdown/tab-detach/generation/disposal scenarios using `TaskCompletionSource` barriers (zero arbitrary sleeps), plus overlapping-request guard and offline `ElmAcquisitionSessionRunner` SQLite integration verification.

### Step 4 — Build, Test, Review, and Author Implementation Documentation
- **Commands:**
  - `dotnet restore <repo>\.wt\d3\OpenVehicleLab.slnx --locked-mode`
  - `dotnet build <repo>\.wt\d3\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1`
  - `dotnet test <repo>\.wt\d3\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1`
- **Docs:** Complete `00_TASK_OVERVIEW.md` through `09_ENGINEERING_LEARNING_GUIDE.md` under `docs/implementation/OVL-D3/` with exact observed outputs and clean commit on `fix/ovl-d3-application-lifecycle`.

### Wave 2 Follow-Up (Explicitly Out of Scope Here)
- Wire `AcquisitionLifecycleController` into `MainWindow.xaml.cs` and `AcquisitionMonitor.xaml.cs` after `OVL-D1` merges.
