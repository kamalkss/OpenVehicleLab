# OVL-D4 — Test and Verification Report (Wave 2A + Wave 2B)

- **Task ID:** `OVL-D4` (Wave 2A + Wave 2B)
- **Branch:** `fix/ovl-d4-session-identity`
- **Merge Commit After D3 Integration:** `2a4a3bd` (`afda4e4` + Wave 2A `c3949ab`)

---

## 1. Executed Commands & Observed Results (Wave 2B Final Edit)

### 1.1 Locked-Mode Restore
```powershell
dotnet restore <repo>\.wt\d4\OpenVehicleLab.slnx --locked-mode
```
- **Exit Code:** `0`
- **Observed Result:** All 11 solution projects restored cleanly against `packages.lock.json` (`OpenVehicleLab.Core`, `OpenVehicleLab.Storage.Sqlite`, `OpenVehicleLab.Desktop` restored; 8 of 11 up-to-date).

### 1.2 Full Release Solution Build (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`)
```powershell
dotnet build <repo>\.wt\d4\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
```
- **Exit Code:** `0`
- **Observed Result:** `Build succeeded. 0 Warning(s), 0 Error(s)` across all 11 projects.

### 1.3 Desktop Test Suite (`OpenVehicleLab.Desktop.Tests` — D1 + D3 + D4 Unit & STA WPF Tests)
```powershell
dotnet test <repo>\.wt\d4\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --verbosity normal
```
- **Exit Code:** `0`
- **Observed Result:** `Total tests: 50`, `Passed: 50`, `Failed: 0`, `Skipped: 0` (`11.0985 Seconds`):
  - 11 `OVL-D1` `AcquisitionTruthfulnessTests` (`Passed`)
  - 1 `DesktopHarnessTests` (`Passed`)
  - 15 `OVL-D3` `AcquisitionLifecycleControllerTests` (`Passed`)
  - 8 `OVL-D3` `WindowAndMonitorLifecycleTests` (`Passed`)
  - 15 `OVL-D4` `SessionIdentityAndSwitchingTests` (`Passed`), including 3 new STA WPF `MainWindow` integration tests:
    - `MainWindowStaOpenSessionFailurePreservesActiveSessionSelectorWorkspaceAndReport`
    - `MainWindowStaDuplicateRun1AcrossTwoWorkspacesStayDistinctInHistoryAndCompareAndClearOnChange`
    - `MainWindowStaOpenWorkspacePopulatesSessionOvlSqliteAndRefusesLegacyAmbiguousHistoryAndLabelsManualDtcs`

### 1.4 Desktop Replay & Simulator End-to-End Smoke
```powershell
dotnet run --file <repo>\.wt\d4\tests\DesktopReplaySmoke.cs -c Release
```
- **Exit Code:** `0`
- **Observed Result:** `Desktop replay + simulator smoke passed.`
