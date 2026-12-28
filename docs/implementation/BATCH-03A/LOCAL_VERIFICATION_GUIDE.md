# Local verification guide (offline, software-only)

Everything below runs on one Windows 11 machine without hardware, network services or remote CI.

## Prerequisites

| Need | Why | How it is checked |
|---|---|---|
| .NET SDK satisfying `global.json` (10.0.404, `latestPatch` roll-forward) | build/test | `verify-all.ps1` runs `dotnet --version` inside the repo |
| PowerShell 7 (`pwsh`) | runs `tools/*.ps1` | you start the script with it |
| Python 3 (`python` on `PATH`, or `OVL_PYTHON_EXECUTABLE`) | oracles; interop tests | `verify-all.ps1` fails if absent |
| C++17 toolchain + CMake >= 3.16 | native fixture producer | `build-native-fixtures.ps1` finds `cl`/`g++`/`clang++` on `PATH`, else Visual Studio / Build Tools via `vswhere` (workload "Desktop development with C++", which also bundles CMake and Ninja). Override the `vswhere` path with `OVL_VSWHERE` |
| Windows desktop session | WPF `DesktopReplaySmoke.cs` only | otherwise reported as SKIP |

Nothing is downloaded or installed by the scripts.

## Commands

```powershell
# Everything (about 3 minutes on a warm machine); exit code 0 only if all mandatory steps passed
pwsh -NoProfile -File tools/verify-all.ps1

# Only the native C++ producer (+ its C++ unit tests); then plain dotnet test works
pwsh -NoProfile -File tools/build-native-fixtures.ps1 [-Clean]
dotnet test OpenVehicleLab.slnx -c Release          # after a Release build

# Variants
pwsh -NoProfile -File tools/verify-all.ps1 -SkipDesktopSmoke      # explicit, loudly reported skip
pwsh -NoProfile -File tools/verify-all.ps1 -Strict                # any skip becomes a failure
pwsh -NoProfile -File tools/verify-all.ps1 -StepTimeoutMinutes 10 -LogDir <dir>
```

`verify-all.ps1` order: prerequisites, `restore --locked-mode`, `build -c Release`, native build + C++ unit tests, one `dotnet test --no-build` per `tests/*/*.csproj`, six Python oracles (including `wire_oracle.py --verify-native <producer>`), desktop smoke. Per-step logs go to a unique temp directory printed at the start (kept on purpose; delete it yourself).

## Expected result (clean checkout, Windows, this machine)

17 steps PASS: Adapters.Wire.Tests 57, Core.Tests 146, Desktop.Tests 81, Protocol.Tests 19, Storage.Tests 137 (all `skipped=0`; the `[Explicit]` benchmarks are not run by default), 6 oracles `OK`, desktop smoke `Desktop replay + simulator smoke passed.`, final line `RESULT: PASSED`.

## Failure semantics

- Missing native fixture/compiler/Python/SDK: step FAIL, dependents NOT RUN, exit 1. Never a silent pass.
- If you run plain `dotnet test` on a clean tree, three interop tests fail with "Compiled native C++ fixture producer not found. Run tools/build-native-fixtures.ps1". This is deliberate (mandatory verification must not silently skip).
- `build-native-fixtures.ps1` exit codes: 2 missing prerequisite, 3 configure/compile error (compiler output shown), 4 native unit tests failed, 5 binary missing after build.
- A hung step is killed (whole process tree) after `-StepTimeoutMinutes` and reported TIMED OUT.

## Known limitations

- The desktop smoke needs an interactive Windows session; it leaks one `%TEMP%\ovl-monitor-*` directory (screenshots) per run (`tests/DesktopReplaySmoke.cs` is not owned by this workstream; see report).
- Test assemblies embed the checkout's absolute path at build time: do not copy a built tree to another directory; rebuild (use `git worktree add`).
- `LocalJsonStorageConcurrencyTests` (Core.Tests) failed intermittently in 2 of 4 full runs made under heavy parallel load (lock timeout; `UnauthorizedAccessException` in `File.Move`), and passes alone. If `verify-all` reports exactly this, re-run `dotnet test tests/OpenVehicleLab.Core.Tests -c Release --no-build --filter FullyQualifiedName~LocalJsonStorageConcurrencyTests` on a quiet machine, and do not run several full verifications at once. It is reported, never hidden.
- Linux/macOS: scripts are written for `pwsh` portability but only Windows was exercised; WPF projects need Windows regardless.
- The native build uses CMake `Release`, `/W4 /WX` (MSVC) or `-Werror`: a newer compiler adding warnings can break it. Hardware, firmware flashing and remote CI are out of scope.
