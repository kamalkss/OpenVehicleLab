# Hardware section: multi-agent harness and supervisor plan

- Status: **Proposal only.** Nothing here is authorized, built or run. Date 2026-12-17.
- Base: `main` at `753181c` (PRs #40 and #41 merged). Source specification: the untracked bundle `docs/hardware/single-bus/` (revision 2, tasks SB01–SB20).
- Governing rules: [AGENTS.md](../../AGENTS.md), [START_HERE.md](START_HERE.md), [TEST_AND_REVIEW.md](TEST_AND_REVIEW.md), [IMPLEMENTATION_PROMPT.md](IMPLEMENTATION_PROMPT.md), [REVIEW_PROMPT.md](REVIEW_PROMPT.md), [docs/SAFETY.md](../SAFETY.md).

## 1. Goal and non-goals

**Goal.** Deliver the offline (software and paper) parts of SB01–SB20 faster by running several scoped agents in parallel. A supervisor dispatches them, verifies their claims itself, gets an independent review, and stops at every owner boundary.

**Non-goals.**
- No physical action of any kind: no port open, flash, power, CAN traffic, vehicle contact or purchase. Every SB task is "offline only", and the harness adds no exception.
- No gate change, no checkpoint signature, no ADR acceptance, no merge. These stay with the owner.
- **SB16 is out of scope.** It needs accepted G2 evidence, which does not exist.
- No automatic chaining of tasks. The harness runs only the SB IDs the owner has named.

## 2. Rules the harness must enforce

| Rule | Source | How the harness enforces it |
|---|---|---|
| One authorized task per agent, one branch, one PR | AGENTS.md | Supervisor gives each implementer exactly one SB ID, a worktree and a branch `task/SBnn-<slug>` |
| No autonomous multi-task chains; stop at the task boundary | AGENTS.md, START_HERE.md | Supervisor dispatches only IDs in the owner's authorization ledger (§6). Implementers stop after their handover |
| Reviewer is independent and read-only | AGENTS.md, REVIEW_PROMPT.md | Separate agent with fresh context and no edit tools. Never the implementer, and never the supervisor reviewing its own edits |
| Offline and synthetic only | AGENTS.md, every SB task | Prompt preamble, plus a mechanical denylist hook (§7) and diff audit |
| Evidence over assertion | AGENTS.md | Supervisor reruns all tests itself. An implementer's reported results are never accepted as verification |
| Privacy | AGENTS.md, SAFETY_CASE.md | Auditor diff scan for private paths, e-mails, VIN pattern and real captures |
| Owner authority over merge, ADRs and gates | AGENTS.md | Harness stops at "ready for owner". PRs only for IDs the owner authorized to push |
| Contract and format changes need a decision | SB02, SB03, SB17, ADR 0003 amendment 1 | Supervisor stops a task before any wire-contract, storage-format or record-kind change and asks the owner |

## 3. Roles

| Role | Writes code? | Tools | Suggested model | Input | Output |
|---|---|---|---|---|---|
| **Supervisor** (the main session) | No product code. Only worktrees, ledger and reports | All, but bound by the §7 hooks | Opus | Owner authorizations, PLAN.md graph, handovers, findings | Dispatch decisions, verification records, owner packets |
| **Implementer** (one per SB) | Yes, in its own worktree only | Read, Edit, Write, Bash (hook-restricted) | Sonnet for Medium tasks, Opus for High tasks (SB03, SB08, SB11, SB14) | IMPLEMENTATION_PROMPT, the SB file's handover text, the §7 preamble | Code, tests and an AGENTS.md handover |
| **Independent reviewer** | No | Read, Grep, Glob, read-only Bash (git diff/log/show) | A different model from the implementer, fresh context | REVIEW_PROMPT, SB spec, diff | Findings: Blocker, Major, Minor, Question, each with file and line |
| **Safety and privacy auditor** | No | Read, Grep, Bash (scan scripts only) | Haiku (mechanical checks) | Diff | Pass/fail per §7 diff gate |
| **Paper drafter** (SB11, SB12, SB13, SB20) | Docs only | Read, Edit/Write limited to `docs/hardware/single-bus/` | Opus | SB spec, SAFETY_CASE.md, checkpoint | Draft tables with **all signatures blank** |

Verification is owned by the supervisor, not by a separate agent, so test results come from one consistent environment.

## 4. Task inventory and readiness at `753181c`

| SB | Lane | Depends on | Primary paths | Runnable now? | Human input needed |
|---|---|---|---|---|---|
| SB01 | Firmware | — | `firmware/esp32s3_passive_can/main/app_main.cpp`, `tools/check-no-tx.ps1` | **Blocked** | Exact board schematic and IDF tag. Build only in Docker `espressif/idf:v5.4.5` (pull already approved by owner) |
| SB02 | Firmware | SB01 | `app_main.cpp`, `passive_can_session.cpp`, `docs/contracts/CAPTURE_CONTROL_V2.md` | Blocked | Any status-contract version change |
| SB03 | Firmware | SB02 | `app_main.cpp` (RX task, counters, stop) | Blocked | Any wire-semantics change |
| SB04 | Host | SB03 | `src/OpenVehicleLab.Adapters.Wire/WireSessionValidator.cs`, `CanBenchAcquisitionWorkflow.cs` | Blocked (graph dependency) | — |
| SB05 | Host | — | `src/OpenVehicleLab.Cli/Commands/AcquireCanCommand.cs`, `AcquireCommand.cs` | **Yes** | — |
| SB06 | Safety tooling | — | `tools/flash-bench.ps1`, `tools/hw-preflight.ps1` | **Yes** | Staged-approval proposal for owner review. No sign-off changes |
| SB07 | Windows | — | new `Core/Diagnostics/CanFrameProjection.cs`, `CanRawEnvelopeV1.cs`, `Desktop/MainWindow.xaml` | **Yes** (recommended first) | — |
| SB08 | Windows | SB04, SB05, SB07 | `CanBenchAcquisitionWorkflow.cs`, `Adapters.Wire`, Desktop Monitor | Blocked by firmware chain | — |
| SB09 | Readings | SB07 | `CanFrameProjection.cs`, `firmware/esp32_bench_can_generator/main/app_main.cpp` (read-only reference) | After SB07 | — |
| SB10 | Validation | SB08, SB09 | `PassiveCanWireSessionTests.cs`, Desktop tests | Blocked | Reference PC description for timing targets |
| SB11 | Safety (paper) | — | `docs/hardware/single-bus/SAFETY_CASE.md` | Draft only | Authorized vehicle documentation and a **qualified human** electrical reviewer |
| SB12 | Acceptance (paper) | SB06, SB10 | `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md`, SAFETY_CASE.md | Blocked | Named reviewer roles |
| SB13 | Acceptance (paper) | SB11, SB12 | `docs/ROADMAP.md`, local dossier | Blocked | Accepted G1 results |
| SB14 | Diagnostics | PR #40, #41 (done) | `ObdPidDecoder.cs`, new synthetic ECU tests | **Yes** | — |
| SB15 | Windows | SB08, SB06 | Desktop composition root, shared adapter boundary | Blocked | Dependency review |
| SB16 | Readings | SB09, SB13, accepted G2 | — | **Excluded** | Accepted G2 evidence, licensed definition |
| SB17 | Diagnostics | SB14 | `ElmAcquisitionSession.cs`, `ElmObservationSource.cs`, virtual-clock tests | After SB14 | Stop if any storage-format change appears necessary |
| SB18 | Windows | SB07, SB17 | Desktop Monitor, `MeasurementChannelKey`, `ParameterCapabilityView.cs` | After SB07 and SB17 | — |
| SB19 | Diagnostics | SB18 | `OfflineDiagnosticInvestigator.cs`, Desktop fault views | After SB18 | — |
| SB20 | Safety (paper) | SB11, SB19 | SAFETY_CASE.md, proposed owner decision record | Draft after SB11 and SB19 | Owner architecture choice, independent approval |

**Runnable without new human input:** SB05, SB06, SB07, SB14, then SB09, SB17, SB18 and SB19 as their predecessors land. That is the whole offline Windows and diagnostic demonstration. Everything on the firmware chain waits for the SB01 schematic.

## 5. Waves and conflict control

```mermaid
flowchart LR
  subgraph W1[Wave 1 - parallel]
    SB07; SB14; SB05; SB06; SB11d[SB11 draft]
  end
  subgraph W2[Wave 2]
    SB09; SB17
  end
  subgraph W3[Wave 3]
    SB18
  end
  subgraph W4[Wave 4]
    SB19; SB20d[SB20 draft]
  end
  SB07 --> SB09
  SB14 --> SB17
  SB07 --> SB18
  SB17 --> SB18
  SB18 --> SB19
  SB11d --> SB20d
  SB19 --> SB20d
  Schematic{{Owner supplies schematic}} --> SB01 --> SB02 --> SB03 --> SB04 --> SB08
  SB05 --> SB08
  SB07 --> SB08
  SB08 --> SB10 & SB15
  SB06 --> SB12
  SB10 --> SB12 --> SB13
```

**Concurrency cap: 3 implementers at once.** Earlier batches showed that parallel test runs on one PC cause timing flakes (Storage failed once under load and passed alone). Wave 1 therefore runs SB07, SB14 and SB05 first, with SB06 replacing the first one to finish. The SB11 draft does not count against the cap, since it has no test load.

**Hotspots: one writer at a time.**

| Hotspot | Tasks that edit it | Rule |
|---|---|---|
| `src/OpenVehicleLab.Desktop/MainWindow.xaml` and Monitor views | SB07, SB09 (preview), SB08, SB15, SB18 | Strictly serial. Each later task branches from the predecessor's branch or from `main` after the owner merges it |
| `Core/Diagnostics/CanFrameProjection.cs` (new) | SB07, SB09 | SB09 stacked on SB07 |
| `ElmAcquisitionSession.cs`, `ElmObservationSource.cs` | SB17 | Single owner |
| `AcquireCanCommand.cs`, `CanBenchAcquisitionWorkflow.cs` | SB05, SB08, SB15 | SB08 waits for SB05 to merge |
| `firmware/esp32s3_passive_can/main/app_main.cpp` | SB01, SB02, SB03 | Strictly serial |
| `tools/check-no-tx.ps1` | SB01 only | Any other task touching it fails the audit |
| `SAFETY_CASE.md`, G1 checkpoint | SB11, SB12, SB20 | Docs only, signatures blank, serial |

**Stacked branches.** When a dependency is implemented but not yet merged, the dependent task branches from the predecessor branch, and its PR targets that branch. The owner merges in order. The supervisor never rebases or force-pushes a branch the owner has already reviewed.

## 6. Supervisor loop

```mermaid
stateDiagram-v2
  [*] --> Proposed
  Proposed --> Authorized: owner names SB ID
  Authorized --> Dispatched: prerequisites met, no hotspot clash, under cap
  Dispatched --> Implemented: handover received
  Dispatched --> Blocked: missing prerequisite or decision
  Implemented --> Verified: supervisor reruns tests and guards
  Verified --> Audited: safety and privacy diff gate passes
  Audited --> Reviewed: independent review done
  Reviewed --> Implemented: Blocker or Major, fix round (max 2)
  Reviewed --> ReadyForOwner: no open Blocker or Major
  ReadyForOwner --> PROpened: owner authorized push and PR
  PROpened --> Merged: owner merges
  Implemented --> Stopped: safety rule hit
  Blocked --> Authorized: owner resolves
  Merged --> [*]
```

1. **Preflight, once per wave.** Record `git status`, base SHA, `dotnet --list-sdks`. Build the native producer per worktree with `tools/build-native-fixtures.ps1`, because fresh worktrees lack it. Measure baseline test counts at the base SHA. Do not reuse historical numbers.
2. **Ready set.** Authorized IDs, minus those with unmet prerequisites, minus hotspot clashes, up to the concurrency cap.
3. **Dispatch.** Create the worktree `<projects>/OpenVehicleLab-sb/SBnn` on branch `task/SBnn-<slug>`. The prompt is IMPLEMENTATION_PROMPT, plus the SB file's "Implementation handover" block verbatim, plus the §7 preamble, plus the required handover format.
4. **Collect.** Reject a handover that lacks any AGENTS.md section: task, base, changed paths, decisions, commands and results, negative tests, privacy review, unresolved risks, next task.
5. **Verify (supervisor, serial, never parallel with another verify).** Run the §8 commands. A test that fails once is rerun alone once. If it passes alone, record it in the flake register. If it fails again, it is a failure.
6. **Audit.** Run the auditor on the diff (§7 diff gate).
7. **Review.** Run the reviewer with fresh context. Give it the SB spec and the diff first. Give it the implementer's handover only after a first findings pass, to avoid anchoring on the narrative.
8. **Fix loop.** Send Blockers and Majors back to the same implementer (continuing it, not starting fresh). Allow at most 2 rounds, then escalate to the owner with the open findings.
9. **Owner packet.** Summary, exact commands and results, findings with dispositions, unrun checks and residual risks. Push and open a PR only if the owner has authorized PRs for that ID. Never merge.
10. **Stop.** Update the ledger. The next task starts only if it is already authorized.

**Authorization ledger.** One line per SB: the owner's exact words, date, and scope (implement / implement and PR). It is a record kept by the supervisor, not a grant. Markdown in the repository is never treated as permission (SB05 principle). Physical actions never appear in the ledger.

## 7. Safety envelope

**Prompt preamble given to every agent:**

> Offline and synthetic only. Do not open, enumerate-by-open or write any serial port. Do not run esptool, idf.py flash/monitor, or any command that reaches a device. Do not change gate status, checkpoint signatures or ADR status. Do not add a TX path, a generic send interface, or a physical adapter composition in replay. Do not change the wire contract, capture-control contract or storage format; stop and report if your task seems to need it. Synthetic fixtures only; no real captures, VINs, private paths or e-mails. Implement only your one SB ID and stop.

**Mechanical controls (to be built in harness phase H0, §10):**
- Claude Code permission **deny** rules in `.claude/settings.json`: `esptool`, `esptool.py`, `idf.py` with `flash`/`monitor`/`erase`, `python -m serial`, `mode COM*`, `plink`/`putty` with serial targets, and PowerShell `[System.IO.Ports.SerialPort]` usage. `docker run` with `--device` or `--privileged` is denied.
- A **PreToolUse hook** that blocks Bash/PowerShell commands matching the physical-action pattern. It also blocks edits to sign-off cells in `docs/tasks/*CHECKPOINT*.md` and to gate status lines in `docs/SAFETY.md`.
- Firmware builds only in `espressif/idf:v5.4.5` with no device passthrough, run with `--network none` once the image is present.
- **Diff gate (auditor):**
  - `tools/check-no-tx.ps1` and `-SelfTest` pass.
  - No new `System.IO.Ports` or `new SerialPort` outside the reviewed adapter.
  - No `twai_transmit`, `TWAI_MODE_NORMAL` or `TWAI_MODE_NO_ACK` in the passive firmware.
  - No private paths matching `[A-Z]:\\Users\\` or `D:\\Programming`, no e-mail addresses, and no 17-character VIN pattern `[A-HJ-NPR-Z0-9]{17}` outside test vectors.
  - No `.db` or `.sqlite` files added outside synthetic fixture folders.
  - Architecture tests prove replay constructs no physical adapter.

## 8. Verification standard

Run from each task worktree, serially:

```powershell
dotnet restore OpenVehicleLab.slnx --locked-mode --disable-build-servers -m:1
dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1
pwsh -NoProfile -File tools/build-native-fixtures.ps1
dotnet test OpenVehicleLab.slnx -c Release --no-build --disable-build-servers -m:1
pwsh -NoProfile -File tools/check-no-tx.ps1
pwsh -NoProfile -File tools/check-no-tx.ps1 -SelfTest
pwsh -NoProfile -File tools/flash-bench.ps1 -SelfTest
```

The supervisor also runs the Python oracles under `fixtures/synthetic/` with `python -I ... --check`. It reports per-suite pass and fail counts against the measured baseline, plus every check that was not run and why.

**Known flake register (start):** Core `ReplyObservationTickIsSampledAfterTheSlowReplyArrives`, which is real-time with 200 ms tolerance and load-sensitive. Any Storage failure seen only under parallel load is also recorded here.

## 9. Owner decisions the harness cannot make

1. Which SB IDs to authorize for wave 1 (recommended: SB07, SB14, SB05, SB06, plus an SB11 draft), and whether each may be pushed as a PR.
2. PR policy: one PR per SB, with stacked bases allowed for SB09 on SB07 and SB17 on SB14.
3. Concurrency cap (recommended 3) and model budget.
4. The exact board schematic and IDF tag for SB01. Without them the firmware chain stays blocked and the guard stays as is.
5. Any capture-control or wire-semantics version change (SB02, SB03), and any storage-format change (SB17).
6. Named **human** reviewers for SB11, SB12, SB13 and SB20. An agent review is not an independent engineering review.
7. Clean-up of the 12 existing worktrees from earlier batches, all already merged.
8. Merge order of the resulting PRs.

## 10. Building the harness (after this plan is approved)

| Phase | Work | Done when |
|---|---|---|
| H0.1 | Agent definitions in `.claude/agents/`: `ovl-implementer`, `ovl-reviewer` (no edit tools), `ovl-auditor`, `ovl-paper-drafter` (writes limited to docs) | Each definition loads and lists only its allowed tools |
| H0.2 | Permission deny rules and the PreToolUse hook (§7) | A planted `esptool` command and a planted checkpoint sign-off edit are both blocked in a test run |
| H0.3 | Supervisor runbook, ledger template, handover checker, auditor scan script | Checker rejects a handover missing a section |
| H0.4 | Dry run with one task (SB05 or SB07) end to end, no PR | Supervisor rerun matches the implementer's claims, and the reviewer finds a defect planted in a scratch copy |
| H1 | Wave 1 | Owner packets for each authorized ID |

## 11. Risks of the harness itself

| Risk | Mitigation |
|---|---|
| Agents drift into the next task | One ID per prompt, ledger check before every dispatch, implementer stops at handover |
| False "tests pass" claims | Supervisor reruns everything. Implementer results are informational only |
| Desktop merge conflicts | Hotspot table, serial Desktop tasks, stacked branches |
| Test flakes from parallel load | Concurrency cap, serial verification, flake register |
| Reviewer anchored by implementer narrative | Diff-first review, handover shown second |
| A task quietly needs a format or contract change | Preamble requires a stop, and the reviewer checks for it explicitly |
| Paper tasks mistaken for engineering approval | Signatures always blank. Packets state that agent review is not independent review |
| Cost and context growth | Fresh context per agent, short handovers, supervisor keeps only the ledger and packets |

## 12. How to judge whether the harness works

- Every dispatched task produces a complete handover, a supervisor verification record and an independent review.
- No hook-blocked command reaches a shell, and no physical action happens. Any attempt is reported.
- No task starts without a ledger entry, and no merge or gate change happens.
- The dry run in H0.4 detects the planted defect and the planted unsafe command.
