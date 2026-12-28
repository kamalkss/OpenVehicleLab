# 15 · Full Verification Report

**Tested commit:** `2b46681242e97b36d2311e48ad3e455ed1cb0043` (`codex/batch-03a-integration`; later commits on the branch are documentation only — verify with `git diff --stat 2b46681..HEAD -- src tests tools`).
**Environment:** Windows 11 Pro 10.0.26300, X64, 8 logical CPUs, .NET SDK 10.0.405 (pin 10.0.404, `rollForward: latestPatch`), runtime 10.0.16, PowerShell 7, Python 3.13, MSVC 19.44 / CMake / Ninja from Visual Studio 2022 Build Tools (found via `vswhere`; not on PATH).

## Command
```
pwsh -NoProfile -File tools/verify-all.ps1        # exit 0, RESULT: PASSED, 17/17 steps
```
Equivalent manual steps (what the script runs): `dotnet restore OpenVehicleLab.slnx --locked-mode`; `dotnet build OpenVehicleLab.slnx -c Release --no-restore`; native fixture build + ctest (`tools/build-native-fixtures.ps1`); `dotnet test <each tests/*/*.csproj> -c Release --no-build`; six Python oracles; `tests/DesktopReplaySmoke.cs` (replay + simulator smoke). Raw logs: `evidence/integration-verify-1.log` (at `8c005a6`, before review fixes) and `evidence/integration-verify-2.log` (at `2b46681`, final).

## Results (final run)

| Step | Result |
|---|---|
| restore `--locked-mode` | PASS (exit 0) |
| Release build | PASS |
| Native C++ build + ctest | PASS (1/1) |
| Adapters.Wire.Tests | 57 passed, 0 failed, 0 skipped |
| Core.Tests | 256 passed, 0 failed, 0 skipped |
| Desktop.Tests | 81 passed, 0 failed, 0 skipped |
| Protocol.Tests | 19 passed, 0 failed, 0 skipped |
| Storage.Tests | 199 passed, 0 failed, 0 skipped |
| Python oracles ×6 (canonical-reference, canonical-interpretation, diagnostics, wire-golden, wire-firmware-capture, wire-native-decode) | all PASS |
| Desktop replay + simulator smoke | PASS |
| **Total .NET tests** | **612 passed, 0 failed, 0 skipped** (baseline clean tree: 437 passed, 3 failed of 440) |

Explicit (opt-in) benchmark tests are excluded from the default run and were executed separately (see `16_PERFORMANCE_COMPARISON.md`): `RecorderThroughputBenchmarkTests` (3 workloads) and `InspectionThroughputBenchmarkTests` passed on both trees. `SqliteInspectionParityBenchmarkTests` (Agent 1's own A/B) was not re-run by the lead.

## Required checks mapping
Core, SQLite/Storage, Protocol, Wire adapter, Desktop (STA) tests; native C++ fixtures; Python independent oracles including canonical evidence and diagnostic interpretation; CSV import regression (incl. new time-semantics suite); storage concurrency; acquisition lifecycle; workspace identity (inside Desktop.Tests); Desktop replay + simulator smoke; clean-worktree verification (Agent 3: fresh worktree under a path containing a space, 17/17 PASS; lead: baseline clean worktree reproducing F-T1).

## Warnings, flakiness and limits (honest)
- Build: 0 warnings, 0 errors (analyzers treat warnings as errors in this repo; two lint errors in the lead's new tests were fixed before commit).
- **Intermittent failure observed before integration** by Agent 3 in `LocalJsonStorageConcurrencyTests` (2 of 4 full runs under heavy parallel load); diagnosed by the reviewer as a transient rename failure (R-002, **fixed with retry**) plus lock starvation (R-003, **open**). The two final runs passed, but a pass does not prove R-003 is absent.
- The final run's `build` step was incremental (7 s); the first integrated run (`evidence/integration-verify-1.log`) was a full build.
- Visual verification: **not performed**. The Desktop smoke is a scripted replay/simulator run; no human or screenshot inspection of the WPF UI was done.
- Not verified: Linux/macOS paths of the scripts; `-Strict` mode; behaviour on a non-UTC host (R-006); recovery of a session with a corrupt prefix (R-009); Windows Defender effect (inferred).
- No hardware was touched; no physical serial port was opened; the CLI `acquire` path was not run.
- Verification of the three lead fixes (R-001/R-002/R-004) consists of their own failing-then-passing tests and this run; they have not been independently re-reviewed.
