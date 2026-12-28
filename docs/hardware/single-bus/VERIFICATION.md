# Offline verification record · 2026-12-17

[Plan](README.md) · [Findings](REVIEW.md)

Windows x64, .NET SDK 10.0.405, MSVC 19.44.35228, CMake 3.31, Windows SDK 10.0.26100. At the time of those tests, local main and GitHub main both pointed to 2c8f79a2cd0466ded8ae855a411566e80d768312. Initial git status -sb clean and tracking origin/main. Review output only under docs/hardware/single-bus. No commits or pushes. Builds use ignored outputs.

## Revision 2 scope

The planning refresh compared local 2c8f79a with GitHub main and origin/main at 68c6123bbc12af002ad7303627a82d57637befb5. At the initial check the local branch was five commits behind. During packaging HEAD and origin/main advanced to 753181c51774367dc1e46a9801ad0c4f0e71cd09. The final bundle accounts for the additional 13-file PR #41 delta, including EvidenceEvent, ElmObservationSource and DiagnosticSessionReplay. Read-only checks included git status -sb, git rev-parse HEAD, git log --oneline HEAD..origin/main, git diff --stat HEAD origin/main and git show of the new ADR, responder contracts and unchanged firmware and checkpoint. The documentation author issued no merge or checkout command. The results below are historical. No build or test of 68c6123 or 753181c is claimed. Revision 2 changes the first proposed software task to SB07. SB01 remains the firmware blocker.

## What ran

The first default locked restore exited 1 without useful diagnostics. Serial restore below exited 0 with two NU1900 warnings. Build exited 0 with three NU1900 warnings including a temporary WPF project, zero errors. NuGet vulnerability metadata was unavailable. No clean dependency-security claim.

```powershell
dotnet restore OpenVehicleLab.slnx --locked-mode
dotnet restore OpenVehicleLab.slnx --locked-mode --disable-build-servers -m:1 -v minimal
dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1 --verbosity minimal
```

First test invocation exited 1. Three interop tests detected the existing default native fixture was stale (Wire 1, Protocol 2). The other 628 passed. No test or timestamp was changed. The following guard, four planted violations and flash argument self-test passed individually (exit 0). The last command's Ninja compiler check failed C1902, exit 1. No esptool execution.

```powershell
pwsh -NoProfile -File tools/check-no-tx.ps1
pwsh -NoProfile -File tools/check-no-tx.ps1 -SelfTest
pwsh -NoProfile -File tools/flash-bench.ps1 -SelfTest
pwsh -NoProfile -File tools/build-native-fixtures.ps1 -BuildDir firmware/protocol/build/audit
```

Rebuilt the portable capture project including protocol and fixture producer using the Visual Studio generator in a separate ignored directory. Configure, Release build and CTest exited 0. Both native suites passed. The Python oracle exited 0 for ten v1.1 vectors including native decode and production parity. Full .NET rerun with that producer exited 0.

```powershell
$cm='C:/Program Files (x86)/Microsoft Visual Studio/2022/BuildTools/Common7/IDE/CommonExtensions/Microsoft/CMake/CMake/bin'
& "$cm/cmake.exe" -S firmware/app/capture -B firmware/app/capture/build/audit -G 'Visual Studio 17 2022' -A x64 && & "$cm/cmake.exe" --build firmware/app/capture/build/audit --config Release && & "$cm/ctest.exe" --test-dir firmware/app/capture/build/audit -C Release --output-on-failure
$producer=(Resolve-Path firmware/app/capture/build/audit/protocol_build/Release/ovl_wire_fixture_producer.exe).Path
& "$HOME/.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe" fixtures/synthetic/wire-v1.1/wire_v11_oracle.py --verify --verify-native $producer
"oracle exit $LASTEXITCODE"
dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1 --verbosity minimal -e OVL_NATIVE_PRODUCER_PATH=$producer
```

| .NET suite | Passed | Failed |
|---|---:|---:|
| Adapters.Wire | 64 | 0 |
| Core | 266 | 0 |
| Desktop | 81 | 0 |
| Protocol | 21 | 0 |
| Storage | 199 | 0 |
| Total | 631 | 0 |

VSTest counted zero skipped in these totals but listed nine separate benchmark cases as skipped (one Core and eight Storage). It warned that the artifacts directory defaulted to temporary storage. No benchmark performance is claimed.

[PassiveCanWireSessionTests](../../../tests/OpenVehicleLab.Adapters.Wire.Tests/PassiveCanWireSessionTests.cs) covers simulated physical-tagged payload persistence, wrong synthetic origin rejection, heartbeat loss deltas, fake duplex start/stop and argument/CRC checks. These prove host behaviour on constructed input. They cannot detect the installer precondition in the target-only app or prove silence. Native host tests compile portable capture code without the ESP-IDF driver.

## Limits and handoff

Target SDK source review used the installed 5.2.7 tree and Espressif's tagged 5.4.5 GitHub files linked in [H1](REVIEW.md). No target build, WPF visual smoke, long-running load measurement, PnP or serial access, flash, electrical validation, live readings or independent engineering sign-off in this review. Existing historical reports remain scoped to their commits. Only public references, repository paths and synthetic examples are included. The original firmware recommendation is [SB01](tasks/SB01.md).
