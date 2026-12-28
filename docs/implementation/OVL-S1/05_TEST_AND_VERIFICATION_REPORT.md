# OVL-S1 — Test and Verification Report

- **Task ID:** `OVL-S1`
- **Merged Commit Audited:** `ea73ebd` (PR #34: `e171fdc`, `c9b0c82`, `f9ae31d` from base `418c8d2`)
- **Verification Branch:** `fix/ovl-s1-verification`
- **Environment:** Windows 10.0.26300 (`X64`), `.NET 10.0.405` SDK (`.NET 10.0.16` runtime), 8 CPUs

---

## 1. Baseline Reproduction of `TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr` (`ea73ebd`)

1. **Sandboxed run (`ea73ebd` baseline):**
   ```powershell
   dotnet test <repo>\.wt\s1\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~TestProcessRunnerTests --logger "console;verbosity=detailed"
   ```
   - **Exit Code:** `1` (`Passed: 5, Failed: 1, Total: 6`, `16.66 s`).
   - **Failure:** `NormalExitCapturesBothStdoutAndStderr` expected `StdErr == "hello-err"` (length 9) but received length 271 starting with `"WARNING: Cannot read the PowerShell configuration file '<USERPROFILE>\\Documents\\PowerShell\\powershell.config.json': Access to the path ... is denied.."`. Even with `-NoProfile`, `pwsh` attempts to read PowerShell's OneDrive config path and writes an access-denied warning to `stderr` inside restricted sandboxes.
2. **Unsandboxed run (`ea73ebd` baseline, `BypassSandbox: true`):**
   - **Exit Code:** `0` (`Passed: 6, Failed: 0, Total: 6`, `13.50 s`).

---

## 2. Post-Remediation Executed Commands & Exact Outputs (`fix/ovl-s1-verification`)

All 4 `pwsh` invocations in `tests/OpenVehicleLab.Core.Tests/Testing/TestProcessRunnerTests.cs` were replaced with a deterministic cross-platform `.NET` child process (`ProcessRunnerChildProgram` + `ProcessRunnerChildAssembly` via `dotnet exec`), preserving every stdout/stderr/timeout/argument assertion.

### Locked Restore & Release Build
```powershell
dotnet restore <repo>\.wt\s1\OpenVehicleLab.slnx --locked-mode
dotnet build <repo>\.wt\s1\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-restore --disable-build-servers -m:1 -v:m
```
- **Restore Exit Code:** `0` (all 10 solution projects restored on `ea73ebd` baseline).
- **Solution Release Build (`ea73ebd` baseline, all 10 projects):** Exit Code `0`, `Build succeeded. 0 Warning(s), 0 Error(s)` (`00:02:08.56`).
- **Core.Tests Release Build (after `TestProcessRunnerTests` edit):** Exit Code `0`, `Build succeeded. 0 Warning(s), 0 Error(s)` (`00:00:27.31`).

### `TestProcessRunnerTests` (Sandboxed & Unsandboxed After Final Edit)
| Mode | Filter / Scope | Exit Code | Passed | Failed | Skipped | Total | Duration |
|---|---|---:|---:|---:|---:|---:|---|
| **Sandboxed** | `FullyQualifiedName~TestProcessRunnerTests` | `0` | 6 | 0 | 0 | 6 | `13.17 s` |
| **Unsandboxed (`BypassSandbox: true`)** | `FullyQualifiedName~TestProcessRunnerTests` | `0` | 6 | 0 | 0 | 6 | `10.26 s` |

### Full Suite Verification (`Core.Tests` & `Storage.Tests` in Release, Sandboxed)
| Test Assembly | Exit Code | Passed | Failed | Skipped / Explicit | Total | Duration | Notes |
|---|---:|---:|---:|---:|---:|---|---|
| `OpenVehicleLab.Core.Tests` | `0` | 125 | 0 | 0 | 125 | `21 s` | Includes `TestProcessRunnerTests` (6/6), `SessionIntegrityRulesTests` (8/8), `CoreDependencyGuardTests` |
| `OpenVehicleLab.Storage.Tests` | `0` | 137 | 0 | 0 (4 `[Explicit]` skipped) | 137 | `55 s` | Re-run after Finding `V1` fix: includes all 38 corruption/contradiction fixtures (with `OpenTerminalSnapshotAsync` + CLI `replay` exit-`6` parity on `AbandonedCorruptionCases`), exact `F-S1` reproduction, `F-S2` preflight, concurrent WAL polling, cancellation |

### Other Solution Test Assemblies (Clean Worktree Caveat)
In `.wt/s1`, `firmware/protocol` native C++ binaries are not prebuilt (gitignored), so native-producer interop tests failed looking for the native executable while all managed tests in those assemblies passed:
- `OpenVehicleLab.Adapters.Wire.Tests`: Exit Code `1` (`56` passed, `1` failed: `NativeCppProducerStreamsThroughProductionAdapterIntoSqliteAndMatchesIndependentReplayDigest` — `"Native C++ producer binary not found; build firmware/protocol first."`, `29 s`).
- `OpenVehicleLab.Protocol.Tests`: Exit Code `1` (`17` passed, `2` failed: `CSharpEncoderStreamsIntoRealNativeCppDecoderForValidAndMalformedFrames` & `RealCompiledNativeCppProducerStreamsIntoCSharpParserAndMapsToCoreEvidence` — `"Compiled native C++ fixture producer not found."`, `14 s`).

### Explicit Performance Benchmark Runs (`ea73ebd`, Release)
```powershell
dotnet test <repo>\.wt\s1\tests\OpenVehicleLab.Storage.Tests\OpenVehicleLab.Storage.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~InspectionThroughputBenchmarkTests --logger "console;verbosity=detailed"
```
- **Run 1 Exit Code:** `0` (`Total tests: 1, Passed: 1`, `16.52 s` total).
- **Run 2 Exit Code:** `0` (`Total tests: 1, Passed: 1`, `29.64 s` total).
- See [`07_PERFORMANCE_REPORT.md`](07_PERFORMANCE_REPORT.md) for full per-workload P50/P95/P99/mean/allocation comparisons.

---

## 3. Verification Coverage Summary & Remediated Defect `V1`

1. **Independent Oracle Parity:** `IndependentStorageIntegrityOracle` agreed 100% with `SqliteSessionStore.InspectAsync` and `OpenTerminalSnapshotAsync` across all 5 valid scenarios, empty valid terminal sessions (`commit_cursor = 0`), active non-terminal sessions, and all 38 corruption/contradiction fixtures (see `08_INDEPENDENT_REVIEW.md` Finding `V3` for minor oracle blind spots).
2. **Exact Audit `F-S1` Reproduction:** `AuditFs1ExactReproductionDeletedRecordInObdDemoFailsInspectAndReplay` verified `InvalidDataException` on `InspectAsync` and `OpenTerminalSnapshotAsync`, CLI exit `6` on `ovl inspect`, `ovl inspect --require-complete`, and `ovl replay --digest`, and unchanged SHA-256 with no `-wal` creation.
3. **Remediated Defect (`V1` — Spec FR-6):** `SqliteCommittedEvidenceReader.OpenTerminalSnapshot` previously checked terminal state *before* `ReadAndValidateClockSegments` and `ValidateAndSummarizeCommittedRecords`. Moving the terminal-state check after segment/record validation (and asserting `OpenTerminalSnapshotAsync` `InvalidDataException` + CLI `ovl replay` exit `6` inside `AbandonedUnsupportedOrDamagedDatabasesAreRejectedByInspectAndRecoveryWithoutMutation`) resolved the mismatch; `OpenVehicleLab.Storage.Tests` re-ran `137/137` passing (`0` failures, `55 s`).

---

## 4. Unrun Checks

- `tests/DesktopReplaySmoke.cs` (Windows WPF UI smoke script): not run (`OpenVehicleLab.Desktop` unmodified in `OVL-S1`).
- Native C++ `firmware/protocol` build + interop tests in `.wt/s1` (outside `OVL-S1` scope).
- Physical hardware tests (`G1`–`G5`): prohibited and unrun by policy.
