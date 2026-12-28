# OVL-S3 — Test and Verification Report

- **Task ID:** `OVL-S3`
- **Branch:** `fix/ovl-s3-concurrent-context-storage`
- **Base Commit:** `ea73ebda2619c42f1eabd5a881637a70e71206fd`

---

## 1. Executed Commands & Observed Outcomes (Post-Final Code Edit)

### Locked-Mode Restore
```powershell
dotnet restore <repo>\.wt\s3\OpenVehicleLab.slnx --locked-mode
```
- **Exit Code:** `0` (all 10 projects restored cleanly from lock files).

### Full Solution Release Build (All 10 Projects)
```powershell
dotnet build <repo>\.wt\s3\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
```
- **Exit Code:** `0`
- **Result:** `Build succeeded. 0 Warning(s), 0 Error(s)` (Elapsed: `00:00:16.37`).

### `CoreDependencyGuardTests`
```powershell
dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~CoreDependencyGuardTests
```
- **Exit Code:** `0`
- **Result:** `Passed! - Failed: 0, Passed: 7, Skipped: 0, Total: 7` (Duration: `11 s`).

### `LocalJsonStorageConcurrencyTests`
```powershell
dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~LocalJsonStorageConcurrencyTests --verbosity normal
```
- **Exit Code:** `0`
- **Result:** `Total tests: 21, Passed: 21` (Duration: `31.5464 s`).

### `LocalJsonStorageBenchmarkTests` (`[Explicit]`)
```powershell
dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~LocalJsonStorageBenchmarkTests --logger "console;verbosity=detailed"
```
- **Exit Code:** `0`
- **Result:** `Total tests: 1, Passed: 1` (Duration: `1.4244 min`; see `07_PERFORMANCE_REPORT.md` for measured numbers).

### Full `OpenVehicleLab.Core.Tests` Suite
```powershell
dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --verbosity minimal
```
- **Exit Code:** `1`
- **Result:** `Failed: 1, Passed: 145, Skipped: 0, Total: 146` (1 `[Explicit]` benchmark `MeasureReadWriteLockScalingAndContentionBenchmarks` skipped by NUnit; Duration: `50 s`).
- **Sole Failure:** Pre-existing sandbox environment issue in `OpenVehicleLab.Core.Tests.Testing.TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr` (`pwsh -NoProfile` cannot read `<USERPROFILE>\Documents\PowerShell\powershell.config.json` inside sandbox, emitting a PowerShell warning to `stderr` instead of `"hello-err"`). All 145 remaining tests (including all 21 `LocalJsonStorageConcurrencyTests` and all 7 `CoreDependencyGuardTests`) passed.

### Full `OpenVehicleLab.Storage.Tests` Suite
```powershell
dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Storage.Tests\OpenVehicleLab.Storage.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --verbosity minimal
```
- **Exit Code:** `0`
- **Result:** `Passed! - Failed: 0, Passed: 137, Skipped: 0, Total: 137` (4 `[Explicit]` benchmarks skipped by NUnit; Duration: `1 m 17 s`).

---

## 2. Unrun Checks

- `tests/DesktopReplaySmoke.cs` (interactive WPF smoke runner) was not run, though `OpenVehicleLab.Desktop` compiled with `0` warnings/`0` errors and `LocalResearchNoteStore` was verified directly by child-process tests `RealChildProcessesDesktopLocalResearchNoteStorePreserveAllDistinctEdits` and `DesktopLocalResearchNoteStoreEnforcesBoundsValidationAndErrorHandling`.
- `OpenVehicleLab.Protocol.Tests` and `OpenVehicleLab.Adapters.Wire.Tests` were not re-run (untouched assemblies; compiled cleanly in `OpenVehicleLab.slnx`).
- `TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr` outside the sandbox OneDrive PowerShell profile restriction.
- Physical hardware gates (`G1`–`G5`): prohibited and unrun by policy.
