# Batch 02 — Full Integrated Verification Report

- **Commit Verified:** `9ddb354` on `integration/ovl-batch-02-reliability`
- **OS:** `Microsoft Windows NT 10.0.26300.0` (`X64`, 8 CPUs)
- **.NET SDK / Runtime:** `.NET SDK 10.0.405` (`13555f31c6`), Host `10.0.16`, `Microsoft.NETCore.App 10.0.16`, `Microsoft.WindowsDesktop.App 10.0.16`
- **Safety Gate Posture:** Gate `G0` (Offline Software) only; zero physical COM ports, CAN TX, firmware flashing, or vehicle connections executed.

---

## 1. Executed Commands After Final Code Edit (`9ddb354`)

| Step | Exact Command | Mode | Exit | Observed Output / Counts / Duration |
|---|---|---|---|---|
| 1 | `dotnet restore <repo>\.wt\integration\OpenVehicleLab.slnx --locked-mode` | Unsandboxed | `0` | All 11 projects restored cleanly (`Core`, `Storage.Sqlite`, `Desktop` restored; 8 up-to-date) |
| 2 | `dotnet build <repo>\.wt\integration\OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1` | Sandboxed | `0` | `Build succeeded. 0 Warning(s), 0 Error(s)` (`00:01:08.02`, all 11 projects) |
| 3 | `dotnet test <repo>\.wt\integration\OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1 --blame-hang-timeout 60s --verbosity minimal -e OVL_NATIVE_PRODUCER_PATH=<repo>\firmware\protocol\build\ovl_wire_fixture_producer.exe` | Sandboxed | `0` | **Total: `440` Passed, `0` Failed, `0` Non-Explicit Skipped** (`3m 08s`; `5` `[Explicit]` benchmarks skipped by default filter) |
| 4 | `dotnet run --file <repo>\.wt\integration\tests\DesktopReplaySmoke.cs -c Release` | Unsandboxed | `0` | `Desktop replay + simulator smoke passed.` (`25s`) |
| 5a | `dotnet test ...\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~LocalJsonStorageBenchmarkTests --logger "console;verbosity=detailed"` | Sandboxed | `0` | `MeasureReadWriteLockScalingAndContentionBenchmarks`: `1/1` Passed (`1m 28s`) |
| 5b | `dotnet test ...\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~SensorFreshnessPerformanceTests --logger "console;verbosity=detailed"` | Sandboxed | `0` | `SyntheticBurstMeasuresCoalescedVsUncoalescedThroughputFlushesAndManagedAllocations`: `1/1` Passed (`2.8239s`) |
| 5c | `dotnet test ...\OpenVehicleLab\.wt\integration\tests\OpenVehicleLab.Storage.Tests\OpenVehicleLab.Storage.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~InspectionThroughputBenchmarkTests --logger "console;verbosity=detailed"` | Sandboxed | `0` | `MeasureInspectAsyncLatencyAndAllocationsAcrossWorkloads`: `1/1` Passed (`8.0376s`) |
| 6 | `git -C <repo>\.wt\integration diff ea73ebda -- docs/audit/05_EVIDENCE_STORAGE_AND_REPLAY.md docs/audit/06_DESKTOP_AND_USER_EXPERIENCE.md` | Sandboxed | `0` | Empty diff (historical `418c8d2` audit files byte-for-byte unchanged) |

---

## 2. Per-Assembly Test Breakdown (`9ddb354`)

| Test Assembly | Passed | Failed | Explicit Skipped | Total Executed | Duration | Key Additions in Batch 02 |
|---|---:|---:|---:|---:|---|---|
| `OpenVehicleLab.Adapters.Wire.Tests` | 57 | 0 | 0 | 57 | `10 s` | Verified with native C++ fixture producer |
| `OpenVehicleLab.Core.Tests` | 146 | 0 | 1 | 146 | `49 s` | `TestProcessRunnerTests` deterministic `.NET` child (6/6 inside sandbox), `OVL-S3` concurrency/child-kill/fault tests (21/21), `CoreDependencyGuardTests` (7/7) |
| `OpenVehicleLab.Desktop.Tests` *(new)* | 81 | 0 | 0 | 81 | `13 s` | `DesktopHarnessTests` (1), `OVL-D1` (11), `OVL-D2` (21+1+1), `OVL-D3` (23+1), `OVL-D4` (14+1), `OVL-D5` (8) |
| `OpenVehicleLab.Protocol.Tests` | 19 | 0 | 0 | 19 | `6 s` | Golden vectors + native C++ encoder/decoder interop |
| `OpenVehicleLab.Storage.Tests` | 137 | 0 | 4 | 137 | `1 m 28 s` | `OVL-S1` parity + Finding `V1` `OpenTerminalSnapshotAsync`/CLI exit `6` on `AbandonedCorruptionCases` |
| **Solution Total** | **440** | **0** | **5** | **440** | **`3 m 08 s`** | Plus `3/3` `[Explicit]` benchmarks verified (`5` explicit total) & `DesktopReplaySmoke.cs` passed |

---

## 3. Environmental Caveats & Unrun Checks

1. **Native C++ Producer Path (`F-T1`):** Clean Git worktrees do not contain the gitignored `firmware/protocol/build/ovl_wire_fixture_producer.exe` build artifact, so `OVL_NATIVE_PRODUCER_PATH` was supplied pointing to `<repo>\firmware\protocol\build\ovl_wire_fixture_producer.exe`; `cmake` and fresh C++ compilation inside `.wt\integration` were not run (`cmake` absent on default `PATH`).
2. **Sustained Recorder Benchmark:** The pre-existing `MeasureSustainedRecordingThroughput(100/1000/5000,3)` explicit benchmark in `Storage.Tests` was not separately invoked in Batch 02 (only `InspectionThroughputBenchmarkTests`, `LocalJsonStorageBenchmarkTests`, and `SensorFreshnessPerformanceTests` ran post-`9ddb354`).
3. **Physical Hardware (`G1`–`G5`):** Intentionally blocked and unrun under Batch 02 Gate `G0` posture.
