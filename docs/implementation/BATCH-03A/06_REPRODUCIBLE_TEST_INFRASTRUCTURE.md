# 06 - Reproducible test infrastructure (F-T1)

Baseline `e5af2ae`. Mechanism: `tools/build-native-fixtures.ps1`, `tools/verify-all.ps1`. Guide: [LOCAL_VERIFICATION_GUIDE.md](LOCAL_VERIFICATION_GUIDE.md).

## 1. Prerequisite inventory

| Prerequisite | Class | Notes |
|---|---|---|
| Sources, `fixtures/synthetic/**` JSON and `*_oracle.py`, `packages.lock.json`, `global.json`, `Directory.Packages.props` | source-controlled input | clean checkout has all |
| `firmware/protocol/build/ovl_wire_fixture_producer(.exe)` | **generated artifact, gitignored** (`**/build/`) | root cause of F-T1; found by 3 tests via fixed candidate list or `OVL_NATIVE_PRODUCER_PATH` |
| `bin/`, `obj/` | generated | tests read `OpenVehicleLab.RepositoryRoot` baked into the assembly at build time |
| .NET SDK 10.0.404+ (latestPatch) | installed external tool | pinned by `global.json`; NuGet restore needs the package cache/network once |
| MSVC/g++/clang++, CMake, Ninja | installed external tool (here: VS 2022 Build Tools; `cl` and CMake are NOT on a normal shell `PATH`) | undocumented before this work |
| Python 3 | installed external tool | oracles; tests use `OVL_PYTHON_EXECUTABLE` or `PATH` |
| `OVL_NATIVE_PRODUCER_PATH`, `OVL_PYTHON_EXECUTABLE` | optional overrides | the build script never relies on them |
| Windows desktop session | environment-dependent | only `tests/DesktopReplaySmoke.cs` (WPF) |
| Hardware | none | no test in scope needs it |
| Undocumented assumptions found | machine-specific | (a) native binary pre-built by hand, (b) `tests/README.md` listed 3 of 5 test projects and no native step, (c) `DesktopReplaySmoke.cs` is outside `OpenVehicleLab.slnx`, run only by hand, (d) it leaks a `%TEMP%\ovl-monitor-*` dir per run |

## 2. Reproduction (F-T1)

Fresh worktree, no `firmware/protocol/build`: `dotnet restore --locked-mode`, `dotnet build -c Release` pass; `dotnet test` of Protocol.Tests fails 2 and Adapters.Wire.Tests fails 1 test ("Compiled native C++ fixture producer not found ..."). Matches the untouched baseline run (Failed 2 + 1; the other three projects pass). The test-side behaviour is already correct: it **fails loudly**, it does not skip, and it has a staleness guard (binary older than C++ source fails). The defect was the missing documented/automated way to produce the binary.

## 3. Design decisions

- **Missing native fixture = hard failure, not skip.** The native-vs-C# interop evidence is mandatory; a skip would let "all green" hide the only check that C++ and C# agree. Alternatives: `Assume.That`-skip (rejected: silent green), checking the binary into git (rejected: opaque binary, stale risk, privacy/provenance), building from a C# test via Process (rejected: couples tests to a compiler search and slows every run).
- **Reuse `firmware/protocol/CMakeLists.txt` unchanged.** No new build system; output directory already matches the tests' first candidate path. Generator: Ninja if available, else NMake (MSVC) / Unix Makefiles.
- **Toolchain discovery without installing anything**: compiler on `PATH`, else `vswhere` -> `vcvars64.bat` environment (imported through a temp `.cmd` file to avoid cmd.exe quoting bugs with spaces/parentheses), CMake/Ninja bundled with VS. Missing -> exit 2 with install guidance.
- **Determinism/safety**: the script refuses any build dir outside `firmware/protocol/` of its own checkout (so `-Clean` can never delete elsewhere), discards a CMake cache whose home directory or generator differs (copied tree), removes a stale producer before building so a failed build cannot be masked by a leftover binary, and ends by asserting the binary exists.
- **verify-all.ps1** runs every step, even after failures, but marks steps whose inputs failed `NOT RUN` (counted as failure). Child processes run with output captured to per-step logs, whole-tree kill on timeout, hermetic env (inherited `OVL_NATIVE_PRODUCER_PATH` is ignored so a stale override cannot satisfy the tests). Arguments containing spaces are quoted (a real bug found by running from a path with a space).
- Test-file changes: only the two assertion **messages** now name `tools/build-native-fixtures.ps1`; assertions are unchanged. `TestProcessRunner*` was reviewed and needed no change (bounded output, timeout, tree kill, start-failure outcome are already covered by `TestProcessRunnerTests`).

## 4. Findings during verification

1. `firmware_capture_oracle.py` imports its sibling `wire_oracle`; running Python with `-I` breaks it. Fixed in the script (`-B`, not `-I`).
2. `diagnostics_oracle.py` does nothing without `--verify` (exit 0); the script passes `--verify`. Other oracles exit non-zero on mismatch (checked: wrong binary and missing binary give exit 1).
3. Core.Tests `LocalJsonStorageConcurrencyTests` is load-sensitive. In 4 full runs made while several agents built concurrently it failed twice with two different symptoms: (a) `ConcurrentThreadsDistinctKeys...` hit the 5 s exclusive-lock timeout (`LocalContextStorageException`); (b) `RealChildProcessesConcurrentDistinctKeyUpsertsAndDeletesLoseZeroUpdates` had a child process die with `UnauthorizedAccessException` in `File.Move` inside `AtomicLockedJsonFile.WriteAtomicallyLocked` (exit -532462766). The class passed 21/21 in 5 of 5 isolated runs and in the other full runs. Not deterministically reproduced; (b) is plausibly a real Windows rename-over-open-file race (AV/indexer or a peer holding the target) and deserves the storage-reliability owner's attention: UNRESOLVED, source not owned here.
4. `DesktopReplaySmoke.cs` leaks one temp directory per run (20 accumulated). Coordination request below.

## 5. Complexity / resources

Native build ~13 s clean, ~7 s incremental (no-op). Full `verify-all` ~2 m 50 s warm / ~4.5 m under contention. Logs are small text files.

## 6. Remaining risk / study next

CMake/MSVC warning-as-error drift on compiler upgrades; Linux/macOS path unexercised; study CMake generators, `vcvars` environment import, and why interop tests guard binary freshness by mtime (clock skew, `git checkout` timestamps).
