# OVL-D3 — Independent Review Report (Wave 1)

- **Task ID:** `OVL-D3` (Wave 1)
- **Review Scope:** All Wave 1 files under `src/OpenVehicleLab.Desktop/Lifecycle/`, `tests/OpenVehicleLab.Desktop.Tests/Lifecycle/`, and `docs/implementation/OVL-D3/`
- **Reviewer Role:** Self-review pass performed after implementation and test runs (does not substitute for external human owner review before merge / Wave 2).

---

## 1. Findings Identified & Resolved During Implementation

### Finding R1 (Concurrency Race): `_inFlightStopTask` Cleanup Across Back-to-Back Generations
- **Location:** `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleController.cs` (`StopRecordingAsync` / `WaitForStopCompletionAsync`).
- **Issue:** Unconditionally setting `_inFlightStopTask = null` after `await workerToAwait` in `WaitForStopCompletionAsync` could race if a caller observed `Completed` and started Cycle 2 + `StopRecordingAsync` before Cycle 1's stop continuation resumed.
- **Resolution:** Captured `long stopGeneration = _generation` when creating `WaitForStopCompletionAsync` and guarded cleanup with `if (_generation == generation) _inFlightStopTask = null;`.

### Finding R2 (Callback Ordering): `SnapshotChanged(Recording)` vs `StartRecordingAsync` Continuation
- **Location:** `src/OpenVehicleLab.Desktop/Lifecycle/AcquisitionLifecycleController.cs` (`HandleRunnerPhaseChanged`).
- **Issue:** Resolving `startedTcs.TrySetResult()` before invoking `EmitSnapshotIfPresent(snapshotToEmit)` allowed `await StartRecordingAsync(...)` callers to resume before `SnapshotChanged` delivered the `Recording` snapshot.
- **Resolution:** Reordered `EmitSnapshotIfPresent(snapshotToEmit)` before `startedTcs.TrySetResult()`.

### Finding R3 (Analyzer / Type Alignment): `CA1707` & Core Record Signatures in Tests
- **Location:** `tests/OpenVehicleLab.Desktop.Tests/Lifecycle/AcquisitionLifecycleControllerTests.cs`.
- **Issue:** Initial test draft used underscores in test method names (`CA1707`) and non-existent helper constructors for `FixedPointValue`, `DecodedDiagnosticMeasurement`, `DiagnosticEntityKind`, and `ParsedDiagnosticTroubleCode`.
- **Resolution:** Renamed all test methods to PascalCase and used exact `OpenVehicleLab.Core` constructors; solution Release build now passes with 0 warnings and 0 errors.

---

## 2. Verification Checklist

| Check | Status | Notes |
|---|---|---|
| Wave 1 strict file isolation | Pass | Only `Lifecycle/` source/test files and `docs/implementation/OVL-D3/` created; `AcquisitionMonitor.xaml*`, `MainWindow.xaml*`, `.csproj`, `.slnx`, `docs/audit/` untouched |
| Offline safety (`Gate G0`) | Pass | Zero physical serial/CAN hardware access; synthetic/scripted transports only |
| `CODE_STYLE.md` one-type-per-file & analyzer rules | Pass | Every file has one primary type matching filename and namespace; `0 Warning(s), 0 Error(s)` |
| `CoreDependencyGuardTests` | Pass | `7/7` passed (`OpenVehicleLab.Core` untouched) |
| All 13 required deterministic lifecycle tests + integration | Pass | `16/16` tests in `OpenVehicleLab.Desktop.Tests` passed with zero sleeps |
