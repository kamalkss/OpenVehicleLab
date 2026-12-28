# Batch 02 — Baseline and Execution Manifest

- **Batch Identifier:** `BATCH-02` — Storage Reliability, Desktop Correctness, Concurrency, Lifecycle and Engineering Assurance
- **Immutable Baseline Commit (`origin/main`):** `ea73ebda2619c42f1eabd5a881637a70e71206fd` (Merge PR #34 — `OVL-S1`)
- **Desktop Test Harness Commit:** `1fe8a88` (`chore(batch-02): add Desktop test harness scaffold and Batch 02 execution manifest`)
- **Integration Branch & Head Code Commit:** `integration/ovl-batch-02-reliability` at `9ddb354` (followed by Batch 02 reconciliation/documentation commit)
- **Safety Gate Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**.

---

## 1. Environment & Tooling Baseline

- **OS:** `Microsoft Windows NT 10.0.26300.0` (`X64`, 8 CPUs)
- **.NET SDK:** `10.0.405` (`Commit: 13555f31c6`), Host `10.0.16`
- **Runtimes:** `Microsoft.NETCore.App 10.0.16`, `Microsoft.WindowsDesktop.App 10.0.16`

---

## 2. Baseline Verification Results on `ea73ebda` (Before Harness Scaffold)

| Command | Mode | Exit | Results Observed |
|---|---|---|---|
| `dotnet restore OpenVehicleLab.slnx --locked-mode` | Unsandboxed | `0` | All 10 solution projects restored |
| `dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1` | Sandboxed | `0` | `0 Warning(s), 0 Error(s)` |
| `dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1 --verbosity minimal` | Sandboxed (isolated worktree without built C++ producer) | `1` | `Storage.Tests`: `137` passed (`4` explicit skipped); `Core.Tests`: `124` passed / `1` failed (`TestProcessRunnerTests.NormalExitCapturesBothStdoutAndStderr` due to sandbox `powershell.config.json` Access Denied stderr warning); `Adapters.Wire.Tests`: `56` passed / `1` failed (`ovl_wire_fixture_producer.exe` absent in fresh worktree); `Protocol.Tests`: `17` passed / `2` failed (`ovl_wire_fixture_producer.exe` absent in fresh worktree) |
| `dotnet test ... --filter FullyQualifiedName~NormalExitCapturesBothStdoutAndStderr` | Unsandboxed | `0` | `1` passed / `0` failed |
| `dotnet run --file tests/DesktopReplaySmoke.cs -c Release` | Unsandboxed | `0` | `Desktop replay + simulator smoke passed.` |

---

## 3. Executed Multi-Wave Worktree & Branch Manifest

| Worktree | Branch | Base Commit | Final Branch Commit | Wave(s) | Status at Completion |
|---|---|---|---|---|---|
| `<repo>\.wt\integration` | `integration/ovl-batch-02-reliability` | `ea73ebd` | `9ddb354` (+ docs commit) | Wave 0, 1, 2B, 2C, 4 | **Integrated / Software verified — awaiting owner acceptance** |
| `<repo>\.wt\s1` | `fix/ovl-s1-verification` | `ea73ebd` | `fe89897` (`b76b4f4` -> `fe89897`) | Wave 1 (`OVL-S1` + `V1`) | Merged into integration (`fbcb296`, `b2f69cc`) |
| `<repo>\.wt\s3` | `fix/ovl-s3-concurrent-context-storage` | `ea73ebd` | `3681408` | Wave 1 (`OVL-S3`) | Merged into integration (`c9758bf`) |
| `<repo>\.wt\audit` | `audit/ovl-comprehensive-engineering` | `ea73ebd` | `9444f6c` | Wave 1 (`Audit`) | Merged into integration (`c2df8d8`) |
| `<repo>\.wt\d1` | `fix/ovl-d1-acquisition-truthfulness` | `1fe8a88` | `ecdd3a8` | Wave 1 (`OVL-D1`) | Merged into integration (`c9ae540`) |
| `<repo>\.wt\d3` | `fix/ovl-d3-application-lifecycle` | `1fe8a88` | `8911151` (`51e2ee8` -> `8911151`) | Wave 1 + Wave 2A (`OVL-D3`) | Merged into integration (`b58f231`, `d57aa20`) |
| `<repo>\.wt\d2` | `fix/ovl-d2-sensor-freshness` | `b2f69cc` | `5743492` (`2b5234c` -> `5743492`) | Wave 2A + Wave 2B (`OVL-D2`) | Merged into integration (`805b501`) |
| `<repo>\.wt\d4` | `fix/ovl-d4-session-identity` | `b2f69cc` | `4c00109` (`c3949ab` -> `4c00109`) | Wave 2A + Wave 2B (`OVL-D4` + `F-A1`) | Merged into integration (`bc0bad6`) |
| `<repo>\.wt\d5` | `fix/ovl-d5-recoverable-context-errors` | `bc0bad6` | `1a3aa32` | Wave 2C (`OVL-D5`) | Merged into integration (`80038c4`) |
| `<repo>` | `fix/OVL-S1-strict-inspection-integrity` | `418c8d2` | `f9ae31d` | Root checkout (untouched) | Preserved untouched; `main` untouched at `ea73ebd` |
