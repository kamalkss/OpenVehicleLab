# 09 · Testing and Verification Report

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Compare [TEST_AND_REVIEW.md](../agents/TEST_AND_REVIEW.md), [OVL-S1 Test Report](../implementation/OVL-S1/05_TEST_AND_VERIFICATION_REPORT.md), and [tests/README.md](../../tests/README.md).

## Executed commands and observed results (`ea73ebd`)

All commands ran in isolated worktree `<repo>\.wt\audit` on Windows (`net10.0` / `net10.0-windows`, `.NET 10.0.405` SDK) with `--disable-build-servers -m:1` and zero hardware/serial access.

| Check | Exact command | Exit code | Passed | Failed | Skipped | Duration | Notes |
|---|---|---:|---:|---:|---:|---:|---|
| Solution restore | `dotnet restore OpenVehicleLab.slnx --locked-mode --disable-build-servers` | `0` | — | — | — | 39 s | Locked-mode NuGet restore across all 10 projects |
| Solution Release build | `dotnet build OpenVehicleLab.slnx --configuration Release --no-restore --disable-build-servers -m:1` | `0` | 10 projects | 0 | 0 | 115.25 s | `0 Warning(s), 0 Error(s)` (`TreatWarningsAsErrors=true`, `AnalysisLevel=latest-recommended`) |
| Solution tests (default env, clean worktree) | `dotnet test OpenVehicleLab.slnx --configuration Release --no-build --disable-build-servers -m:1` | `1` | 335 | 3 | 4 explicit | 5 m 0 s | Breakdown below; all 3 failures are `ResolveFreshNativeProducerPath` because `firmware/protocol/build/` is absent in a clean worktree |
| — `OpenVehicleLab.Adapters.Wire.Tests` | *(included above)* | — | 56 | 1 | 0 | 14 s | Failed: `NativeCppProducerStreamsThroughProductionAdapterIntoSqliteAndMatchesIndependentReplayDigest` (missing native binary) |
| — `OpenVehicleLab.Core.Tests` | *(included above)* | — | 125 | 0 | 0 | 21 s | Includes `CoreDependencyGuardTests`, `CanonicalEncoderTests`, `SessionIntegrityRulesTests`, `TestProcessRunnerTests` |
| — `OpenVehicleLab.Protocol.Tests` | *(included above)* | — | 17 | 2 | 0 | 10 s | Failed: `CSharpEncoderStreamsIntoRealNativeCppDecoderForValidAndMalformedFrames`, `RealCompiledNativeCppProducerStreamsIntoCSharpParserAndMapsToCoreEvidence` |
| — `OpenVehicleLab.Storage.Tests` | *(included above)* | — | 137 | 0 | 4 explicit | 3 m 35 s | Includes 48 `OVL-S1` integrity/parity tests (`AuditFs1ExactReproductionDeletedRecordInObdDemoFailsInspectAndReplay`, 34 terminal + 4 abandoned `F-S2` fixtures, concurrent WAL polling); 4 `[Explicit]` benchmarks skipped |
| `Protocol.Tests` with `OVL_NATIVE_PRODUCER_PATH` | `$env:OVL_NATIVE_PRODUCER_PATH = '<repo>\firmware\protocol\build\ovl_wire_fixture_producer.exe'; dotnet test tests/OpenVehicleLab.Protocol.Tests/OpenVehicleLab.Protocol.Tests.csproj --configuration Release --no-build --disable-build-servers -m:1` | `0` | 19 | 0 | 0 | 12 s | Native C++ <-> C# bidirectional framing & golden vectors verified against prebuilt main-repo native binary (`12/9/2026`) |
| `Adapters.Wire.Tests` with `OVL_NATIVE_PRODUCER_PATH` | *(same session env var)* `dotnet test tests/OpenVehicleLab.Adapters.Wire.Tests/OpenVehicleLab.Adapters.Wire.Tests.csproj --configuration Release --no-build --disable-build-servers -m:1` | `0` | 57 | 0 | 0 | 18 s | Native C++ -> `WireObservationSource` -> SQLite -> `ReplayEngine` digest parity verified |

## Unrun checks & environmental exclusions

* **Native C++ CMake/CTest (`firmware/protocol`, `firmware/app/capture`) & Python oracles (`fixtures/synthetic/*/*.py`):** Not executed in this worktree (`cmake` and `python` are unavailable on `PATH` in this Windows environment).
* **ESP-IDF `v5.4.5` firmware compilation (`firmware/esp32s3_synthetic/`):** Not executed locally (requires ESP-IDF `v5.4.5` toolchain / container).
* **`tests/DesktopReplaySmoke.cs`:** Not executed (standalone file-based WPF app script outside `OpenVehicleLab.slnx`).
* **`[Explicit]` benchmarks (`InspectionThroughputBenchmarkTests`, `RecorderThroughputBenchmarkTests`):** Skipped by NUnit `[Explicit]` attribute in the ordinary test run.
* **Physical hardware tests (`G1`–`G5`, `ovl acquire --port COM5`):** Prohibited and unrun by policy.

## Test suite quality and coverage review

* **Strengths:**
  * Independent verification oracles exist across all core invariants (`reference_oracle.py`, `interpretation_oracle.py`, `diagnostics_oracle.py`, `wire_oracle.py`, `firmware_capture_oracle.py`, and `IndependentStorageIntegrityOracle.cs`).
  * Concurrency/crash tests (`CrashRecoveryAndOwnershipTests.cs`, `LifecycleReliabilityRegressionTests.cs`, `UsbSyntheticAcquisitionWorkflowTests.cs`) coordinate with `ManualResetEventSlim`, `TaskCompletionSource`, `SqliteWriterFaultHook`, and child-process ready files rather than arbitrary sleep polling.
  * Architecture tests (`CoreDependencyGuardTests`, `HardeningAndArchitectureTests`) inspect actual MSBuild items, `packages.lock.json`, and compiled assembly metadata.
* **Coverage gaps:**
  * `OpenVehicleLab.Desktop` has no unit/integration test project inside `OpenVehicleLab.slnx` (only `CT/Diagnostics/DesktopAndCorrelationRegressionTests.cs` tests Core helpers, missing `DesktopSessionService.ListSessionIds` -> `F-A1` and WPF lifecycle -> `F-D1`–`F-D5`).
  * `tests/DesktopReplaySmoke.cs:44,83,119,130,161` uses `Thread.Sleep(10..15)` dispatcher polling loops and weak post-stop assertions (`06_DESKTOP_AND_USER_EXPERIENCE.md:100`).
  * No concurrent multi-writer test exercises `LocalVehicleHistoryStore`, `LocalGuidedInvestigationStore`, or `LocalResearchNoteStore` (`F-S3`).

## Findings

### F-T1 · Clean checkout/worktree `dotnet test` fails 3 native-interop tests without prebuilt C++ binaries, while remote CI & Desktop smoke remain disconnected

* **Severity:** Medium · **Confidence:** High · **Disposition:** `Confirmed by execution` (open at `ea73ebd`)
* **Affected files & symbols:** `tests/OpenVehicleLab.Protocol.Tests/Interoperability/GoldenVectorAndNativeInteropTests.cs:462-477`, `tests/OpenVehicleLab.Adapters.Wire.Tests/WireDurableRecordingIntegrationTests.cs:532-552`, `tests/DesktopReplaySmoke.cs`, `docs/ROADMAP.md:3`.
* **Source evidence:**
  * `ResolveFreshNativeProducerPath()` in both test files searches `firmware/protocol/build/{,Release/,Debug/}ovl_wire_fixture_producer.exe` or `OVL_NATIVE_PRODUCER_PATH`, failing with `Assert.That(resolved, Is.Not.Null)` if neither exists.
  * Remote CI workflows were removed (`docs/ROADMAP.md:3`), and `tests/DesktopReplaySmoke.cs` is excluded from `OpenVehicleLab.slnx`.
* **Reproduction procedure:** Create a clean git worktree/clone at `ea73ebd`, restore, build, and run `dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1` without building `firmware/protocol` first.
* **Expected vs Actual behaviour:**
  * *Expected:* Either documented local one-command test script builds `firmware/protocol` before `dotnet test` (and fails clearly if CMake is absent), or native interop tests are explicitly categorized/gated with clear setup instructions.
  * *Actual:* `dotnet test OpenVehicleLab.slnx` exits `1` with 3 failures in a fresh worktree (`Protocol.Tests` 2/19 failed, `Adapters.Wire.Tests` 1/57 failed), while setting `OVL_NATIVE_PRODUCER_PATH` produces `338/338` passes.
* **Consequences:** Fresh developer clones, worktrees, and automated verification runners see 3 test failures unless they separately build `firmware/protocol` or set `OVL_NATIVE_PRODUCER_PATH`; Linux ASan/UBSan and ESP-IDF builds lack automated CI execution.
* **Recommendation:** Add a documented local verification script (e.g. PowerShell) building `firmware/protocol`, running Python oracles, running `dotnet test`, and running `DesktopReplaySmoke.cs`, and add a Desktop unit test project for `DesktopSessionService` / `LocalResearchNoteStore`.
* **Dependencies:** None.
* **Acceptance criteria:** Documented reproducible local test entrypoint achieves `338/338` `.NET` passes plus C++/Python checks without ad-hoc environment variables.
