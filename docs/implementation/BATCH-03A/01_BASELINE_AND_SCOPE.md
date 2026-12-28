# 01 · Baseline and Scope

Status: **Batch 03A in progress** (offline software only). Author: Agent 0 (lead). Dates are actual (2026-12-17).

## 1. Baseline actually established

| Item | Value |
|---|---|
| Repository | `kamalkss/OpenVehicleLab` (private) |
| Baseline commit | `e5af2ae54fa1e38a9c11d8d8dcf594ae93f301a5` = `main` = `origin/main` (merge of PR #35, Batch 02) |
| Newer work on main since the reviewed baseline? | **No.** Previously reviewed baseline and current `main` are the same commit. |
| Working tree | Clean at start. |
| SDK | `global.json` pins `10.0.404`, `rollForward: latestPatch`; installed `10.0.405` (accepted by roll-forward). |
| Host | Windows 11 Pro 10.0.26300, PowerShell 7 / Git Bash. |
| C++ compiler on PATH | **None** in the bash shell (`g++`, `clang++`, `cl`, `cmake` absent). Relevant to F-T1. |
| Master plan v1.1+ | **Not available** to this batch (no master-plan file in the repo). Authoritative sources used instead: `AGENTS.md`, `docs/audit/*`, `docs/implementation/BATCH-02/*`, ADRs. Recorded as a limitation. |

### Re-established verification of the baseline (clean detached worktree, Release)

Commands (run in a fresh `git worktree add --detach <path> e5af2ae`, no untracked files):

```
dotnet restore OpenVehicleLab.slnx --locked-mode      -> exit 0
dotnet build   OpenVehicleLab.slnx -c Release --no-restore -> exit 0, 0 warnings, 0 errors
dotnet test    OpenVehicleLab.slnx -c Release --no-build   -> exit 1
```

| Test project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| Protocol.Tests | 17 | **2** | 0 | 19 |
| Adapters.Wire.Tests | 56 | **1** | 0 | 57 |
| Desktop.Tests | 81 | 0 | 0 | 81 |
| Core.Tests | 146 | 0 | 0 | 146 |
| Storage.Tests | 137 | 0 | 0 | 137 |
| **Total** | **437** | **3** | **0 reported** (benchmark tests print `Skipped` lines but the runner counts them as passed; see below) | 440 |

The 3 failures are all "Compiled native C++ fixture producer not found" — **F-T1 reproduced exactly** in a clean worktree. Batch 02's reported "440 passed, 0 failed" therefore depended on a previously generated, gitignored `firmware/protocol/build/` directory; this is a historical result, not a clean-checkout result. Explicit skips: `MeasureInspectAsyncLatencyAndAllocationsAcrossWorkloads`, `MeasureSustainedRecordingThroughput` (x3 workloads), plus a read/write-lock benchmark (benchmark-gated tests, not failures).

Raw log: `evidence/baseline-run.log` (copied from the run).

## 2. Authorized scope (Batch 03A)

Authorization source: owner's Batch 03A execution instruction (chat, 2026-12-17). Software-only. Findings in scope: F-S4, F-DG1, F-T1, F-C1, F-DG2, F-DG3, F-R1, F-R2, F-FW2 (software-only part), F-P1, F-SEC1; plus RT1/AN1/AI1 research and specification. Out of scope and untouched: `F-FW1` and all physical gates `G1`–`G5`, firmware changes, hardware, merge to `main`, publication, license selection, visibility changes.

## 3. State vocabulary used in all Batch 03A reports

`Implemented` ≠ `Tested` ≠ `Independently reviewed` ≠ `Integrated` ≠ `Merged` ≠ `Owner accepted` ≠ `Physically validated` ≠ `Released`. Every status in these documents names exactly which of these has actually happened. Nothing in Batch 03A is Merged, Owner accepted, Physically validated or Released.

## 4. Historical reconciliation

Several Batch 02 documents say PR #35 is "awaiting merge" / "awaiting owner acceptance". Facts: PR #35 **is merged** (`e5af2ae`). Owner acceptance of Batch 02 has **no evidence in the repository**, so it is left as "merged, owner acceptance not recorded". See `19_ACCEPTANCE_AND_HANDOVER.md` for the status table. Historical reports are preserved; status addenda are added instead of rewriting them.
