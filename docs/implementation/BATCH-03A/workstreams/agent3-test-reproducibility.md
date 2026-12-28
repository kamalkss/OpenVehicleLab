# Agent 3 - test infrastructure / clean-worktree reproducibility (F-T1)

Branch `codex/batch-03a-test-reproducibility`, base `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5`. Concepts, prerequisite inventory, design alternatives and findings: [06_REPRODUCIBLE_TEST_INFRASTRUCTURE.md](../06_REPRODUCIBLE_TEST_INFRASTRUCTURE.md). Commands: [LOCAL_VERIFICATION_GUIDE.md](../LOCAL_VERIFICATION_GUIDE.md).

## Finding reconciliation

| Claim | Reproduced? | Root cause | Fix | Test evidence | Status |
|---|---|---|---|---|---|
| F-T1a: clean worktree `dotnet test` fails 3 native-interop tests | Yes: baseline run (Failed 2 Protocol + 1 Wire) and own clean worktree, message "Compiled native C++ fixture producer not found" | gitignored `firmware/protocol/build/` artifact, no documented/automated way to make it, compiler not on PATH | `tools/build-native-fixtures.ps1` (existing CMakeLists, vswhere/vcvars discovery), `verify-all.ps1` orders native before tests; tests stay hard-fail | clean worktree with path containing a space: `verify-all` 17/17 PASS (run3); native-only failure modes below | Fixed (tooling); tests intentionally not skipping |
| F-T1b: `DesktopReplaySmoke.cs` outside slnx | Yes | file-based app, manual | run as last step of `verify-all` on Windows (`dotnet run --file`), explicit SKIP elsewhere/with flag | PASS in runs 1, 3, final | Fixed (integrated locally); leaks temp dir (coordination) |
| Undocumented: tests/README stale | Yes | | README updated | | Fixed |

Failure-mode tests of the tooling (all exercised): missing compiler (`OVL_VSWHERE` bogus) exit 2 and no build dir; failed compilation (injected syntax error) exit 3 with cl diagnostics, no producer left; stale CMake cache from other source dir discarded; BuildDir outside tree refused (exit 2); read-only C++ sources build fine; repeat run incremental (~7 s) idempotent; two concurrent builds in two worktrees both OK; paths with spaces (found/fixed the Start-Process quoting bug); child timeout (`-StepTimeoutMinutes 0.04`) killed `dotnet build` and native step, dependents NOT RUN, exit 1, no stray cl/ninja processes; native oracle disagreement (`wire_oracle.py --verify-native` against wrong binary and missing binary) exit 1; missing mandatory prerequisites yield FAIL, never skip.

## Commands and results (this machine, Windows 11, SDK 10.0.405, MSVC 19.44)

- `pwsh -NoProfile -File tools/verify-all.ps1` in a fresh worktree (no bin/obj/build): restore, build, native (ctest 1/1) PASS; Wire 57, Core 146 (run3; 145/146 in two runs, see flake), Desktop 81, Protocol 19, Storage 137, 6 oracles, desktop smoke. Run 3: `RESULT: PASSED`, 17 steps, 2 m 50 s, exit 0. Final-commit fresh worktree: `RESULT: FAILED`, exit 1, solely `LocalJsonStorageConcurrencyTests.RealChildProcesses...` (Access denied in File.Move), passes 4/4 alone.
- Total tests at default: 440 (57+146+81+19+137), skipped 0.

## Resource measurements
Native clean build 13 s, incremental 7 s; full verify 2 m 50 s (quiet) to 4 m 30 s (contended). Single sample set, noisy machine.

## Unresolved / coordination requests
1. `tests/DesktopReplaySmoke.cs` (not owned): wrap its `Directory.CreateTempSubdirectory("ovl-monitor-")` in try/finally delete (leaks one directory per run; 20 accumulated).
2. Core storage owner: load-sensitive `LocalJsonStorageConcurrencyTests` failures (see doc section 4, item 3); possible real race in `AtomicLockedJsonFile.WriteAtomicallyLocked` rename on Windows.
3. A killed (timed-out) native step can leave `%TEMP%\ovl-vcvars-*.cmd` (a few bytes) behind. Accepted.
4. Not verified: Linux/macOS; `-Strict`; absence of `python`; a missing-`dotnet` run.

## Privacy review
Scripts and docs contain no host paths, usernames or captures; only `<repo>`-relative paths. No packages, SDK pin or lock files changed; firmware sources untouched; no hardware or network access.

## Study next
CMake generator/cache semantics; Windows process-tree kill (`taskkill /T`) versus job objects; mtime-based freshness guards; NUnit vs. hard-fail-vs-skip policy for mandatory evidence.
