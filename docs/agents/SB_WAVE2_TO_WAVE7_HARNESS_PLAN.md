# OpenVehicleLab — Single-Bus Multi-Parallel Agentic Harness Plan (Wave 0 & Waves 2–7)

- **Status:** **Proposal — awaiting owner Wave 0 and Wave 2 authorization.** Nothing in this plan authorizes port opens, flashing, CAN transmission, vehicle contact, gate sign-off, ADR amendment, PR push, or merge.
- **Scope:** Completes all **15 remaining offline tasks** in the single-bus delivery plan (`SB01`–`SB04`, `SB08`–`SB13`, `SB15`, `SB17`–`SB20`), while keeping **`SB16` excluded** (requires accepted `G2` vehicle capture evidence and a licensed vehicle definition).
- **Predecessor:** Extends [HARDWARE_HARNESS_PLAN.md](HARDWARE_HARNESS_PLAN.md) (Wave 1 baseline `753181c`) after completion of Wave 1 (`SB05`, `SB06`, `SB07` + fixes, `SB14`).
- **Workspace placeholders:** `<REPO_ROOT>`, `<WORKTREE_ROOT>`, `<IDF_PATH>` (local ESP-IDF `v5.2.7` install). Never commit literal local machine paths, personal emails, or real VIN strings.

---

## 1. Header & Baseline Snapshot

### 1.1 Wave 1 Completion State (Merged on `origin/main`)

| Wave 1 Task | PR & Merge Commit | Scope Delivered | Status |
|---|---|---|---|
| `SB05` | PR #42 (`46c816e`) | Closed-by-default physical open denial (`OpenAuthorizer`, `PhysicalOpenGate`, SetupAPI present-device USB enumeration, arrival-stamp replug check, multi-assembly `BuildIdentity`, 1h default / 24h max grants) | Merged on `origin/main` |
| `SB06` | PR #43 (`0d87442`) | Strict staged artifact verification (`tools/artifact-policy.ps1`, hardened `tools/flash-bench.ps1`, mandatory `backup_sha256` on write, reparse-point rejection at every path component, binary `partition-table.bin` MD5 validation) | Merged on `origin/main` |
| `SB07` | PR #44 (`ff4189f`) + PR #46 (`b256f5d`) | Read-only raw CAN frame projection + bounded WPF `CanFrameMonitor` + Wave 1 fixes 7.1–7.3 (follows workspace/session switch, detail panel + append index navigation, off-UI-thread SQLite loading) | Merged on `origin/main` |
| `SB14` | PR #45 (`6a60937`) | Offline single-transceiver diagnostic reader (`SingleRequestDiagnosticReader`, decode before evidence ledger, bounded capacities, poison-after-timeout epoch, `7F .. 78` pending handling, duplicate ambiguity) | Merged on `origin/main` |

### 1.2 Baseline Divergence & Governance Boundaries

- **Local/remote sync item (`B1`):** Local `main` contains unpushed documentation commit `abe6276` (`docs` — 29 files adding `docs/agents/HARDWARE_HARNESS_PLAN.md`, `docs/agents/WAVE1_FIX_PLAN.md`, and `docs/hardware/single-bus/`), while `origin/main` stands at `b256f5d` (PR #46, `SB07` fixes 7.1–7.3). Wave 0 reconciles these onto one immutable `<BASE_SHA>` before any worktree branches are created.
- **Excluded task:** **`SB16`** (`Qualify the first real broadcast reading offline`) stays **excluded** until Gate `G2` produces accepted physical capture evidence and an applicable licensed definition exists.
- **Governing authorities (all agents must read applicable subset before editing):**
  - [AGENTS.md](../../AGENTS.md)
  - [SAFETY.md](../SAFETY.md) and [PUBLICATION.md](../PUBLICATION.md)
  - [START_HERE.md](START_HERE.md), [TEST_AND_REVIEW.md](TEST_AND_REVIEW.md), [IMPLEMENTATION_PROMPT.md](IMPLEMENTATION_PROMPT.md), [REVIEW_PROMPT.md](REVIEW_PROMPT.md)
  - ADRs: [0001-foundation.md](../adr/0001-foundation.md), [0002-offline-engine.md](../adr/0002-offline-engine.md), [0003-rt1-exchange-timing-and-partial-adapter-errors.md](../adr/0003-rt1-exchange-timing-and-partial-adapter-errors.md)
  - Contracts: [EVIDENCE.md](../contracts/EVIDENCE.md), [CANONICAL.md](../contracts/CANONICAL.md), [WIRE.md](../contracts/WIRE.md), [CAPTURE_CONTROL_V2.md](../contracts/CAPTURE_CONTROL_V2.md)
  - Single-bus docs: [PLAN.md](../hardware/single-bus/PLAN.md), [DATA_PATH.md](../hardware/single-bus/DATA_PATH.md), [HANDOFF.md](../hardware/single-bus/HANDOFF.md), [SAFETY_CASE.md](../hardware/single-bus/SAFETY_CASE.md), [REVIEW.md](../hardware/single-bus/REVIEW.md)

---

## 2. Verified Hardware Reference Baseline (Schematic Audit — Unblocks `SB01` & `SB11`)

> **Governance note:** This section records the **owner-supplied schematic baseline** from the uploaded PCB/schematic documentation for offline software and safety planning (`SB01`, `SB11`). It is **not** machine verification or physical gate sign-off; Gate `G1` still requires physical execution of all checkpoint items in [OVL-007-G1-BENCH-CHECKPOINT.md](../tasks/OVL-007-G1-BENCH-CHECKPOINT.md).

### 2.1 Node A MCU Board (`ESP32-S3-WROOM-1` — `M0N16R8`)

- **Module:** `ESP32-S3-WROOM-1` (`M0N16R8`: 16 MB Quad SPI Flash + 8 MB Octal PSRAM).
- **Power & Support:** `CJ6107A33K3W` 3.3 V LDO (`5V` via `D1`/`D2` Schottky diodes from USB-C -> `3.3 V`), `WS2812B` RGB LED (`U1`, driven via `RGB` `0 Ω` solder jumper on `GPIO48`).
- **Dual USB-C topology:**
  - `USB2` (`ESP32-S3 Type-C USB&OTG`): Wired directly to `GPIO19` (`D−`) and `GPIO20` (`D+`). Reserved exclusively for binary `OVL-CAPTURE-CONTROL-2` (RX) and `OVL-WIRE-1` v1.1 (TX).
  - `USB1` (`USB to serial CH343P`): Wired to `GPIO43` (`U0TXD`) and `GPIO44` (`U0RXD`) with TX/RX LEDs and DTR/RTS (`Q1`/`Q2`) auto-program circuit to `CHIP_PU`/`GPIO0`. Reserved strictly for ROM/boot/IDF logs; never an `ovl` protocol endpoint.
- **Assigned CAN RX Pin:** `GPIO4` (`J1` pin 4) -> Adafruit CAN Pal `CAN1_RX` (`JP2` pin 5).

### 2.2 Hard-Excluded GPIOs on Node A (`M0N16R8` Board)

| GPIO(s) | Header Location | Function / Board Attachment | Exclusion Reason |
|---|---|---|---|
| `GPIO0` | `J2` pin 13 | `BOOT` button + `Q2` RTS strap (`ST-1185S`) | Bootloader strapping pin; toggled by CH343P RTS |
| `GPIO3` | `J1` pin 12 | `JTAG` strapping + `R11` (`10 kΩ`) / `USB-JTAG` jumper | Boot strapping / USB-JTAG selection pin |
| `GPIO19`, `GPIO20` | `J2` pins 20, 19 | `USB2` `D−`, `D+` | Native USB Serial/JTAG data channel |
| `GPIO26`–`GPIO32` | Internal only | Internal SPI Flash | Connected to internal 16 MB QIO flash |
| `GPIO35`, `GPIO36`, `GPIO37` | `J2` pins 12, 11, 10 | **Octal PSRAM (`SPIIO6`, `SPIIO7`, `SPIDQS`)** | Dedicated to embedded 8 MB Octal PSRAM on `M0N16R8` |
| `GPIO38`, `GPIO47`, `GPIO48` | `J2` pins 5, 16, 15 | `GPIO48` -> `WS2812B` (`RGB` jumper); `38`/`47` clone variance | Onboard addressable LED / clone strapping variance |
| `GPIO39`–`GPIO42` | `J2` pins 9–6 | `MTCK`, `MTDO`, `MTDI`, `MTMS` | JTAG interface pins |
| `GPIO43`, `GPIO44` | `J2` pins 2, 3 | `U0TXD`, `U0RXD` (`CH343P` + TX/RX LEDs) | UART0 diagnostic log bridge |
| `GPIO45`, `GPIO46` | `J2` pin 14, `J1` pin 13 | `VSPI`, `LOG` strapping pins | VDD_SPI / ROM boot log strapping pins |

### 2.3 Selected Isolated `SB01` Dummy `tx_io` Pad

- **Primary choice:** **`GPIO11` (`J1` pin 17)** (verified clean backup: **`GPIO13`**, `J1` pin 19).
- **Justification from schematic:**
  - Direct trace from `ESP32-S3-WROOM-1` (`U4` pin 19) to `J1` pin 17 with zero onboard pull-ups, resistors, LEDs, straps, flash, PSRAM, USB, UART, or JTAG connections.
  - Passes ESP-IDF `v5.2.7` `twai_driver_install` predicate `GPIO_IS_VALID_OUTPUT_GPIO(tx_io)` (unlike `TWAI_IO_UNUSED = -1`, which `twai.c` rejects with `ESP_ERR_INVALID_ARG` even in `TWAI_MODE_LISTEN_ONLY`).
  - Physically well separated on `J1` from `GPIO4` (`J1` pin 4), `3V3` (`J1` pins 1–2), and `5V0` (`J1` pin 21), reducing jumper/solder-bridge risk.
  - Left **physically unconnected** on header `J1`.
- **Critical safety invariant:** Leaving `GPIO11` unconnected satisfies software configuration + physical header isolation, **NOT** the hardware transmit interlock by itself. Hardware silence on the bus is independently enforced by hard-tying the transceiver pins in §2.4.

### 2.4 Transceiver Baseline — Adafruit CAN Pal rev A (`NXP TJA1051T/3`)

- **Internal architecture (from CAN Pal rev A schematic):**
  - `IC3` (`AP3602` charge pump) converts `VCC` (`3.3 V`) -> `5.0 V` for `TJA1051T/3` pin 3 (`+5V`), while pin 5 (`VIO`) stays `3.3 V` to match ESP32-S3 GPIO levels cleanly.
  - Split CAN termination (`SW2` `EG1390`): two `60 Ω` resistors (`R10`, `R11`) with `4.7 nF` (`C1`) center-tap to `GND` = `120 Ω` differential when `ON`.
- **Node A Hardware Double-Interlock Wiring (`JP2`):**
  - `JP2` pin 4 (`CAN1_TX` -> `TJA1051T/3` pin 1 `TXD`) **hard-wired to `3V3`** (permanently recessive).
  - `JP2` pin 3 (`CAN1_S` -> `TJA1051T/3` pin 8 `S` Silent Mode) **hard-wired to `3V3`** (transmitter output stage disabled in silicon).
  - `JP2` pin 5 (`CAN1_RX` -> `TJA1051T/3` pin 4 `RXD`) -> `GPIO4` (`J1` pin 4).
  - Neither `CAN1_TX` nor `CAN1_S` ever connects to any ESP32 GPIO.
- **`SB11` / Gate `G2` Vehicle Disqualification Record (from schematic):**
  - Adafruit CAN Pal rev A has **zero galvanic isolation** (shares common `GND` between bus and host USB/PC), **zero automotive CAN TVS/ESD surge protection**, **zero +12 V load-dump/reverse-polarity protection**, and an **accessible manual `SW2` termination switch** capable of adding an illegal third `120 Ω` stub to a vehicle bus.
  - Therefore, CAN Pal rev A is suitable **only** for the USB-powered `G1` isolated bench and is **disqualified from direct `G2` vehicle connection** without an independently reviewed isolated/protected front-end evaluated in `SB11`.

### 2.5 Pinned Firmware Build Environment

- Toolchain: local ESP-IDF `v5.2.7` install at `<IDF_PATH>` (owner decision 2026-12-18; replaces the earlier `v5.4.5` Docker pin).
- Execution policy: build offline with the component manager disabled and a build directory outside the source tree. Never run `flash`, `monitor` or any command that opens a port.

---

## 3. Bottleneck Register & Architectural Contention Matrix

### 3.1 Four Structural Bottlenecks

| ID | Bottleneck | Impact if Unmanaged | Harness Resolution |
|---|---|---|---|
| `B1` | **Local/Remote `main` divergence** (`abe6276` local `docs` vs `b256f5d` PR #46) | Agents branch off missing either `SB07` fixes or `single-bus` specs | **Wave 0** reconciles `abe6276` + `b256f5d` into one immutable `<BASE_SHA>` before dispatching Wave 2 |
| `B2` | **Serial P0 Firmware & Wire Critical Path** (`SB01 -> SB02 -> SB03 -> SB04`) | Merge conflicts in `app_main.cpp`, invalid telemetry assumptions in `Adapters.Wire`, blocks `SB08`/`SB10`/`SB12`/`SB15` | Dedicate **Lane 1** serially to `SB01 -> SB02 -> SB03 -> SB04`, while **Lanes 2–3** clear independent software and paper work in parallel |
| `B3` | **Desktop & Workflow Hotspots** (`MainWindow.xaml`, Monitor controls, `CanBenchAcquisitionWorkflow.cs`) | Parallel WPF or workflow edits introduce semantic lifecycle races and stale dispatcher state | Enforce strict **one writer per wave** on Desktop Monitor & workflow files: `SB09` (W2) -> `SB18` (W3) -> `SB19` (W4) -> `SB08` (W6A) -> `SB15` (W6B) |
| `B4` | **Physical-Gate & Human Sign-Off Boundaries** | Agents accidentally alter checkpoint approvals, ADR semantics, or `CAPTURE_CONTROL_V2` wire contracts | Hard safety preamble, `PreToolUse` / permission denylist, mandatory blank signatures on paper tasks (`SB11`–`SB13`, `SB20`), explicit contract-change stop gate, `SB16` kept excluded |

### 3.2 Hotspot File Ownership & Serialization Matrix

| Hotspot Path | Authorized Owner Sequence (Strictly Serial — Never Concurrent) | Enforcement Rule |
|---|---|---|
| `firmware/esp32s3_passive_can/main/app_main.cpp` | `SB01` (W2) -> `SB02` (W3) -> `SB03` (W4) | Serial in Lane 1; each task branches after predecessor merges (or explicitly stacked base if owner-approved) |
| `tools/check-no-tx.ps1` | **`SB01` (W2) ONLY** | Any commit touching `tools/check-no-tx.ps1` in any other task fails Auditor diff gate immediately |
| `firmware/app/capture/src/passive_can_session.cpp`, `docs/contracts/CAPTURE_CONTROL_V2.md` | `SB02` (W3) -> `SB03` (W4) | Stop and request Owner decision before any incompatible protocol/status change |
| `src/OpenVehicleLab.Adapters.Wire/WireSessionValidator.cs`, `src/OpenVehicleLab.Cli/Commands/CanBenchAcquisitionWorkflow.cs` | `SB04` (W5) -> `SB08` (W6A) | Serial across waves; `SB08` cannot start until `SB04` & `SB05` & `SB07` are integrated |
| `src/OpenVehicleLab.Core/Diagnostics/CanFrameProjection.cs` (+ `CanFrameProjection*.cs`) | **`SB09` (W2) ONLY** | Exclusive to `SB09` |
| `src/OpenVehicleLab.Core/Diagnostics/ElmAcquisitionSession.cs`, `ElmObservationSource.cs` | **`SB17` (W2) ONLY** | Exclusive to `SB17`; stop if `ovl.obd.raw.v2` or storage-schema change looks needed |
| `src/OpenVehicleLab.Desktop/MainWindow.xaml*`, `AcquisitionMonitor.xaml*`, `CanFrameMonitor.xaml*`, `Core/Diagnostics/ParameterCapabilityView.cs`, `Core/Diagnostics/OfflineDiagnosticInvestigator.cs` | `SB09` preview (W2, read/minimal CAN view link only) -> `SB18` (W3, Monitor RPM/coolant + `ParameterCapabilityView`) -> `SB19` (W4, Fault views + `OfflineDiagnosticInvestigator`) -> `SB08` (W6A, Monitor capture workflow) -> `SB15` (W6B, Desktop composition root USB lease) | Never two Desktop UI writers in the same wave |
| `docs/hardware/single-bus/SAFETY_CASE.md`, `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md`, `docs/ROADMAP.md` | `SB11` (W3) -> `SB20` (W5) -> `SB12` (W7) -> `SB13` (W7) | Docs-only paper lane; **all human approval/signature cells remain blank** |

---

## 4. Agent Topology, Roles, Permissions & Concurrency Governance

### 4.1 Agent Role Matrix

| Role | Writes Files? | Allowed Scope & Tools | Isolation / Diversity Rule |
|---|---|---|---|
| **Supervisor** (Main Orchestrator) | Worktree admin, Owner Ledger, Verification Reports only (no product code edits) | Runs serial host verification, maintains ledger, dispatches agents, assembles Owner Packets | Single point of truth for test counts; never trusts Implementer self-reported test numbers without re-running |
| **Implementer** (`ovl-implementer`, 1 per active SB) | Yes — strictly inside `<WORKTREE_ROOT>/SBnn` and its declared file-ownership allowlist | Read, Edit, Write, offline dotnet/CMake/Python/IDF commands allowed by §9 | One SB task per agent; fresh worktree; stops permanently at mandatory handover |
| **Paper Drafter** (`ovl-paper-drafter` for `SB11`, `SB12`, `SB13`, `SB20`) | Docs only — strictly inside task's allowed `.md` paths | Read codebase/specs, Edit/Write authorized `.md` files; signatures left blank | Does not run test suites; explicitly marks all unverified items as requiring human engineering review |
| **Safety & Privacy Auditor** (`ovl-auditor`) | No (read-only) | Read, Grep, `git diff`, `check-no-tx.ps1` checks | Runs automated §9 diff gate on every branch before review |
| **Independent Reviewer** (`ovl-reviewer`) | No (read-only) | Read, Grep, `git diff`, `git show` | **Must be fresh context and a different agent/model from the Implementer and Supervisor.** Reads spec + diff **first** before seeing Implementer narrative |

### 4.2 Hard Execution Caps

1. **Maximum concurrent implementers = 3** (`<= 3` active coding/test worktrees at once). Paper drafters (`SB11`, `SB20`) have zero build/test load and may run alongside up to 3 code implementers, or occupy Lane 3 cleanly without starving CPU.
2. **Strict serial verification = 1 at a time:** Supervisor runs `tools/verify-all.ps1`, `dotnet test`, native CMake builds, and IDF builds **strictly one worktree at a time** on this Windows host. Earlier batches proved concurrent test runs trigger transient lock-timeout flakes in `AtomicLockedJsonFile` and load-sensitive failures in `ReplyObservationTickIsSampledAfterTheSlowReplyArrives`.
3. **Never share a worktree** between two agents, and never rebase or force-push a branch already presented to the Owner.

---

## 5. End-to-End Dependency & Lifecycle Diagrams

### 5.1 Master Wave & Lane Flow (`Wave 0` through `Wave 7`)

```mermaid
flowchart LR
  W0["Wave 0 - Sync main + verify-all + Lock BASE_SHA"] --> SB01
  W0 --> SB09
  W0 --> SB17

  subgraph L1["Lane 1 - P0 Firmware and Wire Critical Path (Serial)"]
    SB01["W2: SB01 - TWAI GPIO11 + check-no-tx"] --> SB02["W3: SB02 - Startup state + StatusPing"]
    SB02 --> SB03["W4: SB03 - Cutoff, DLC, watchdog"]
    SB03 --> SB04["W5: SB04 - Bus ID + telemetry veto"]
  end

  subgraph L2["Lane 2 - Readings and Diagnostic Replay"]
    SB09["W2: SB09 - Std 0x100 sequence decoder"]
    SB17["W2: SB17 - ELM ADR 0003 context"] --> SB18["W3: SB18 - WPF per-ECU RPM/coolant"]
    SB18 --> SB19["W4: SB19 - DTC + freeze-frame attribution"]
  end

  subgraph L3["Lane 3 - Safety and Acceptance Paper (Blank Signatures)"]
    SB11["W3: SB11 draft - Protected G2 design"] --> SB20["W5: SB20 draft - Active reader limits"]
    SB19 --> SB20
  end

  SB04 --> SB08["W6A: SB08 - Shared CLI/WPF workflow"]
  SB08 --> SB10["W6B: SB10 - Load, burst, soak suite"]
  SB08 --> SB15["W6B: SB15 - Closed-policy USB lease"]
  SB09 --> SB10
  SB10 --> SB12["W7: SB12 draft - Bounded G1 decision packet"]
  SB11 --> SB13["W7: SB13 draft - G2 acceptance spec"]
  SB12 --> SB13
```

### 5.2 Per-Task Supervisor Lifecycle State Machine

```mermaid
stateDiagram-v2
  [*] --> Proposed
  Proposed --> Authorized : Owner ledger entry recorded
  Authorized --> WorktreeReady : Prereqs met, no hotspot clash, under cap
  WorktreeReady --> Dispatched : Prompt + Preamble + Spec injected
  Dispatched --> Blocked : Contract gap, missing prereq, or safety stop
  Dispatched --> SafetyHalted : Prohibited action or unauthorized file edit
  Dispatched --> HandoverReceived : Complete 9-section AGENTS handover returned
  HandoverReceived --> SupervisorVerified : Serial full verify-all + guards PASS
  HandoverReceived --> Dispatched : Verify fails (fix inside task budget)
  SupervisorVerified --> DiffAudited : Automated privacy + no-TX + scope gate PASS
  DiffAudited --> IndependentlyReviewed : Diff-first Pass 1 then Pass 2 review
  IndependentlyReviewed --> Dispatched : Blocker or Major found (max 2 fix rounds)
  IndependentlyReviewed --> ReadyForOwner : Zero open Blockers or Majors
  ReadyForOwner --> EscalatedToOwner : 2 fix rounds exhausted with open findings
  ReadyForOwner --> PROpened : Owner explicitly authorizes push and PR
  PROpened --> Merged : Owner merges PR to main
  Blocked --> Authorized : Owner resolves blocker or updates decision
  Merged --> [*]
```

---

## 6. Wave 0 — Pre-Execution Baseline & Harness Preflight Runbook

Execute **all six steps below** in `<REPO_ROOT>` before dispatching **Wave 2**. Stop immediately if any step fails unexpectedly.

### Step 0.1 — Reconcile Local `main` (`abe6276`) with `origin/main` (`b256f5d`)

Requires Owner authorization to linearize/integrate local `docs` commit `abe6276` onto `origin/main`:

```powershell
Set-Location <REPO_ROOT>
git status -sb
git log --oneline -n 3 HEAD
git log --oneline HEAD..origin/main
# After explicit owner confirmation:
git rebase origin/main
# Record resulting immutable base commit:
git rev-parse HEAD
```

Expected outcome: Clean working tree (`## main...origin/main [ahead 1]` or synced after owner push), containing PR #46 (`SB07` fixes) AND `docs/hardware/single-bus/` specs. Save exact 40-char SHA as `<BASE_SHA>`.

### Step 0.2 — Record Host Toolchain & SDK Inventory

```powershell
dotnet --list-sdks
python --version
git -C <IDF_PATH> describe --tags
```

### Step 0.3 — Verify Offline Firmware Toolchain Readiness (Zero Hardware Access)

```powershell
. <IDF_PATH>\export.ps1
idf.py --version
```

Must report `ESP-IDF v5.2.7`. If the install is missing, stop and request Owner authorization before downloading anything.

### Step 0.4 — Establish Immutable `<BASE_SHA>` Verification Baseline

Run sequentially (never concurrently with anything else):

```powershell
pwsh -NoProfile -File tools/verify-all.ps1 -Strict
pwsh -NoProfile -File tools/check-no-tx.ps1
pwsh -NoProfile -File tools/check-no-tx.ps1 -SelfTest
pwsh -NoProfile -File tools/flash-bench.ps1 -SelfTest
```

Record exact per-project pass/fail counts (`Core`, `Storage`, `Protocol`, `Adapters.Wire`, `Desktop`), native CTest counts, Python oracle counts, `DesktopReplaySmoke`, and `[Explicit]` skipped counts for `<BASE_SHA>`. Never substitute historical counts from earlier commits.

### Step 0.5 — Inspect & Clean Stale Worktrees (Owner-Approved Only)

Run `git worktree list` to verify no stale branch/worktree holds locks inside `<WORKTREE_ROOT>`. Do not delete any existing directory without explicit owner permission.

### Step 0.6 — Initialize Owner Authorization Ledger

Create a working copy of the §13 Ledger (in the Supervisor session notes / local tracker, never fabricating grants) containing `<BASE_SHA>`, date, and the Owner's exact quoted authorization for Wave 2 IDs.

---

## 7. Complete Wave-by-Wave Execution Schedule (Waves 2–7)

> **Integration rule between waves:** Default policy is **merge predecessor PR(s) to `main` before starting the next dependent wave**. If the Owner instead chooses **stacked branches**, branch directly from the reviewed predecessor branch head (targeting that predecessor PR), and **never rebase or force-push** any branch after the Owner has started reviewing it.

| Wave | Parallel Lanes & Branches | Prerequisite State | Allowed Write Boundaries (Per Lane) | Stop / Escalation Gates | Exit Gate (Before Next Wave) |
|---|---|---|---|---|---|
| **Wave 2** *(3 parallel: 1 FW + 2 SW)* | **L1:** `SB01` (`task/sb01-twai-isolated-tx`)<br>**L2:** `SB09` (`task/sb09-can-sequence-decoder`)<br>**L3:** `SB17` (`task/sb17-elm-exchange-context`) | Wave 0 `<BASE_SHA>` verified & Owner Ledger updated; Owner approved `GPIO11` (`J1` p17) | **L1:** `firmware/esp32s3_passive_can/main/app_main.cpp`, `tools/check-no-tx.ps1`, firmware/tooling docs/tests<br>**L2:** `CanFrameProjection*.cs`, `esp32_bench_can_generator/main/app_main.cpp` (only if fixture ref/docs need alignment — do not add active host comms), Core/Storage/Desktop CAN tests & minimal CAN view link<br>**L3:** `ElmAcquisitionSession.cs`, `ElmObservationSource.cs`, Core/Storage virtual-clock & `ElmEvidenceRecordingTests` | **L1:** Stop if `check-no-tx` misses multiline/override plant or `v5.2.7` symbol check shows any `twai_transmit*`.<br>**L3:** **Hard stop** if `SB17` appears to require `ovl.obd.raw.v2` or new SQLite record kinds beyond PR #41 (`ADR 0003` Amendment 1). | All 3 pass serial `verify-all.ps1` + `SB01` ESP-IDF `v5.2.7` build & ELF symbol check + Auditor diff gate + Diff-first Review + Owner packet/merge |
| **Wave 3** *(3 parallel: 1 FW + 1 WPF + 1 Paper)* | **L1:** `SB02` (`task/sb02-passive-startup-health`)<br>**L2:** `SB18` (`task/sb18-per-ecu-monitor-ui`)<br>**L3:** `SB11` (`task/sb11-g2-protected-design-draft`) | `SB01` merged (for `SB02`); `SB07` + `SB17` merged (for `SB18`); `<BASE_SHA>` (for `SB11`) | **L1:** `firmware/esp32s3_passive_can/main/app_main.cpp`, `firmware/app/capture/`, `docs/contracts/CAPTURE_CONTROL_V2.md`, native capture tests<br>**L2:** `Core/Diagnostics/ParameterCapabilityView.cs`, `Desktop/Acquisition/MeasurementChannelKey.cs`, `AcquisitionMonitor.xaml*`, Desktop STA tests<br>**L3:** `docs/hardware/single-bus/SAFETY_CASE.md` + local dossier template (docs only) | **L1:** **Hard stop** before altering any `CAPTURE_CONTROL_V2` command ID, payload layout, or breaking v1.1 wire semantics.<br>**L3:** Must keep all human reviewer/sign-off cells blank. | Serial `verify-all.ps1`, ESP-IDF `v5.2.7` (`L1`), STA Desktop smoke (`L2`), Diff gate + Independent review + `SB11` completeness audit |
| **Wave 4** *(2 parallel: 1 FW + 1 Diag/WPF)* | **L1:** `SB03` (`task/sb03-receive-cutoff-watchdog`)<br>**L2:** `SB19` (`task/sb19-fault-freeze-frame-attribution`) | `SB02` merged (for `SB03`); `SB18` merged (for `SB19`) | **L1:** `firmware/esp32s3_passive_can/main/app_main.cpp` (`TwaiRxTask`, `ReadTwaiCounters`, `StopAndUninstallTwai`), `firmware/app/capture/`, native capture tests & golden/v1.1 vectors only if reviewed<br>**L2:** `Core/Diagnostics/OfflineDiagnosticInvestigator.cs`, Desktop fault views, synthetic fault fixtures & tests | **L1:** **Hard stop** if `SB03` requires a wire header/record-type change (`OVL-WIRE-1`) or new control opcode (`CAPTURE_CONTROL_V2`). Must never touch `tools/check-no-tx.ps1`. | `SB03` native + ESP-IDF `v5.2.7` verification (DLC 9, blocked sink, worker timeout, host loss, late counter snapshot); `SB19` dual-ECU fault tests |
| **Wave 5** *(2 parallel: 1 Host + 1 Paper)* | **L1:** `SB04` (`task/sb04-bus-id-telemetry-validation`)<br>**L2:** `SB20` (`task/sb20-active-reader-architecture-review`) | `SB03` merged (for `SB04`); `SB11` + `SB19` merged (for `SB20`) | **L1:** `WireSessionValidator.cs`, `CanBenchAcquisitionWorkflow.cs`, `WireSessionOptions`, `Adapters.Wire.Tests`<br>**L2:** `docs/hardware/single-bus/SAFETY_CASE.md` + `docs/adr/` **PROPOSED** draft only (`Status: Proposed`) | **L1:** Must preserve all `v1.0` & backward-compatible `v1.1` tests.<br>**L2:** No firmware code changes, no ADR acceptance by agent, signatures blank. | `SB04` strict bus/counter/error-veto negative tests green; `SB20` tabletop failure blocks verified |
| **Wave 6A** *(1 Serial Integration Task)* | **L1:** `SB08` (`task/sb08-shared-capture-workflow`) | `SB04` + `SB05` + `SB07` merged | `CanBenchAcquisitionWorkflow.cs`, `src/OpenVehicleLab.Adapters.Wire/`, `src/OpenVehicleLab.Desktop/` Monitor views (`AcquisitionMonitor`/`CanFrameMonitor`), fake-stream tests | **Hard stop** if WPF gains a direct `System.IO.Ports` reference (`Core` & `Desktop` dependency tests must forbid physical serial leakage in `SB08`). | Identical CLI & WPF cancellation/stop semantics on fake duplex streams; zero stale callbacks after session replace |
| **Wave 6B** *(2 parallel after `SB08`)* | **L1:** `SB10` (`task/sb10-load-burst-soak-validation`)<br>**L2:** `SB15` (`task/sb15-closed-policy-usb-lease`) | `SB08` + `SB09` merged (for `SB10`); `SB08` + `SB06` merged (for `SB15`) | **L1:** `tests/OpenVehicleLab.Adapters.Wire.Tests/PassiveCanWireSessionTests.cs`, `tests/OpenVehicleLab.Desktop.Tests/`, deterministic duplex fake & benchmark reports<br>**L2:** Desktop composition root, shared adapter endpoint lease & `Adapters.Wire` / `Cli` host lease arbitration tests | **L2:** **Hard stop** if architectural dependency review flags `Core` or replay taking a dependency on `System.IO.Ports`. Ordinary builds must remain locked closed-by-default. | `SB10` 12k/4k zero-loss + 1h bounded synthetic soak + p95 UI < 150 ms & stop < 3 s metrics recorded; `SB15` port-swap + concurrent CLI/WPF lease arbitration proven with fakes only |
| **Wave 7** *(2 Serial-in-Docs Paper Tasks)* | **L1 then L2 (or strictly disjoint doc files):**<br>`SB12` (`task/sb12-g1-decision-packet`) -> `SB13` (`task/sb13-g2-acceptance-spec`) | `SB06` + `SB10` merged (for `SB12`); `SB11` + `SB12` merged (for `SB13`) | **`SB12`:** `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md` + `docs/hardware/single-bus/SAFETY_CASE.md`<br>**`SB13`:** `docs/ROADMAP.md` (`OVL-009` / `OVL-010`) + local applicability dossier template | Never mark any Gate `G1`–`G5` passed; keep every human signature/approval column blank (`OUTSTANDING` / `NOT GIVEN`). | Final integrated `tools/verify-all.ps1 -Strict`, `check-no-tx.ps1 -SelfTest`, `flash-bench.ps1 -SelfTest`, privacy scan, and complete Batch/Wave Owner Acceptance Packet |

---

## 8. Per-Task Engineering Specification Cards (`SB01`–`SB20`)

### Card `SB01` — Reconcile TWAI Driver with Physical Silence
- **Wave / Lane / Priority / Complexity:** Wave 2 · Lane 1 · **P0** · Medium
- **Branch / Worktree:** `task/sb01-twai-isolated-tx` · `<WORKTREE_ROOT>/SB01`
- **Prerequisites & Base:** Wave 0 `<BASE_SHA>` + Owner confirmation of `GPIO11` (`J1` pin 17) & local ESP-IDF `v5.2.7`.
- **Owned Paths (Write):** `firmware/esp32s3_passive_can/main/app_main.cpp` (`InstallAndStartListenOnlyTwai` & pin constants), `tools/check-no-tx.ps1` (+ planted violation self-tests), `docs/hardware/` / `docs/tasks/` notes scoped strictly to recording `GPIO11` rationale (no sign-off changes).
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB01.md`, `docs/hardware/single-bus/REVIEW.md` (`H1`), `docs/contracts/WIRE.md`.
- **Technical Invariants & Pitfalls:**
  - Replace `TWAI_IO_UNUSED` (`-1`, rejected by `twai.c` `GPIO_IS_VALID_OUTPUT_GPIO`) with centralized constant `kTwaiIsolatedDummyTxGpio = GPIO_NUM_11` (`J1` pin 17), documented as **physically unconnected on header `J1`**, non-PSRAM, non-strapping, non-USB, non-UART.
  - Keep `TWAI_MODE_LISTEN_ONLY` and `g_config.tx_queue_len = 0U` unchanged.
  - Tighten `tools/check-no-tx.ps1` so **only** that single centralized isolated assignment is permitted — **reject generic relaxation**! Strip block comments `/* ... */` as well as line comments `// ...`, catch multiline `TWAI_GENERAL_CONFIG_DEFAULT(...)` spans, catch post-assignment struct field overrides (`\.tx_io\s*=`, `g_config\.tx_io\s*=`), and preserve zero matches for `twai_transmit*`, `TWAI_MODE_NORMAL`, `TWAI_MODE_NO_ACK`, `twai_initiate_recovery`, `twai_reconfigure_alerts`.
- **Mandatory Positive & Negative Tests:**
  1. Offline ESP-IDF `v5.2.7` compile exits `0` with zero warnings in `main/`.
  2. Linked ELF symbol inspection (`xtensa-esp32s3-elf-nm` / `objdump`) confirms **0 references** to `twai_transmit` or `twai_transmit_v2` in final firmware ELF.
  3. `tools/check-no-tx.ps1` passes on repo, and `tools/check-no-tx.ps1 -SelfTest` catches planted `-1` (`TWAI_IO_UNUSED`), connected/other GPIO pin, multiline `TWAI_GENERAL_CONFIG_DEFAULT`, post-config `.tx_io = ...` override, `TWAI_MODE_NORMAL`, non-zero `tx_queue_len`, and `twai_transmit` call.
- **Stop / Escalation Triggers:** Stop if `v5.2.7` compiler rejects `GPIO11` or if any TX symbol gets linked transitively through IDF drivers.

---

### Card `SB02` — Make Passive Startup & Health Explicit
- **Wave / Lane / Priority / Complexity:** Wave 3 · Lane 1 · **P0** · Medium
- **Branch / Worktree:** `task/sb02-passive-startup-health` · `<WORKTREE_ROOT>/SB02`
- **Prerequisites & Base:** `SB01` merged to `main`.
- **Owned Paths (Write):** `firmware/esp32s3_passive_can/main/app_main.cpp` (`app_main`), `firmware/app/capture/include/ovl/firmware/passive_can_session.hpp`, `firmware/app/capture/src/passive_can_session.cpp`, `firmware/app/capture/tests/`, `docs/contracts/CAPTURE_CONTROL_V2.md` (clarifying `StatusPing` behavior only — no breaking opcodes).
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB02.md`, `REVIEW.md` (`H2`), `DATA_PATH.md`, `contracts/WIRE.md`.
- **Technical Invariants & Pitfalls:**
  - Currently `app_main.cpp` emits `Hello` **before** installing/starting TWAI and launching `TwaiRxTask`, and `StatusPing` only pumps while active.
  - Extract a pure C++17 host-testable startup state transition around injected driver install/start/worker creation/hello-write outcomes.
  - Require driver install + `twai_start()` + confirmed RX worker readiness **before** reporting ready/capturing (if `Hello` precedes ready or accompanies it, readiness must explicitly reflect installed+started+worker-alive, without breaking `OVL-WIRE-1` v1.1 decoding).
  - Explicitly define `StatusPing` behavior across `Idle`, `Starting`, `Capturing`, and latched `Fault` states in `CAPTURE_CONTROL_V2.md`. **Never auto-retry** driver install or arm capture on `StatusPing`.
  - Account cleanly for frames arriving between `twai_start()` and readiness confirmation without inventing timestamps.
- **Mandatory Positive & Negative Tests:**
  1. Inject failures individually at `twai_driver_install`, `twai_start`, worker task creation, and `Hello` write -> assert **no false ready**, **no leaked RX worker**, explicit fault state or bounded host timeout.
  2. Two consecutive `Start` commands -> at most one worker created (second refused explicitly while active/faulted).
  3. `StatusPing` in `Idle`, `Starting`, active before first 1s heartbeat, and `Fault` -> deterministic documented response in all 4 states.
- **Stop / Escalation Triggers:** **Hard stop** before introducing an incompatible wire version, new `OVL-WIRE-1` message type, or changing the 12-byte `OVL-CAPTURE-CONTROL-2` binary frame layout.

---

### Card `SB03` — Close the Receive Window Without Silent Loss
- **Wave / Lane / Priority / Complexity:** Wave 4 · Lane 1 · **P0** · **High**
- **Branch / Worktree:** `task/sb03-receive-cutoff-watchdog` · `<WORKTREE_ROOT>/SB03`
- **Prerequisites & Base:** `SB02` merged to `main`.
- **Owned Paths (Write):** `firmware/esp32s3_passive_can/main/app_main.cpp` (`TwaiRxTask`, `ReadTwaiCounters`, `StopAndUninstallTwai`), `firmware/app/capture/include/`, `firmware/app/capture/src/`, `firmware/app/capture/tests/`. (**Forbidden:** `tools/check-no-tx.ps1`.)
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB03.md`, `REVIEW.md` (`H2`, `H5`, `H6`), `DATA_PATH.md`, `contracts/WIRE.md`.
- **Technical Invariants & Pitfalls:**
  - Today `app_main.cpp` reads counters **before** stopping RX, silently returns zeros when `twai_get_status_info` fails, clips `DLC > 8` to 8 instead of rejecting/counting invalid DLC, does not confirm worker exit before uninstalling TWAI, and `PumpAvailable` drains an arbitrary queue without a service quantum or bounded host-loss watchdog.
  - Define an explicit acquisition cutoff + explicit RX worker quiescence acknowledgement (never uninstall TWAI or reset shared SPSC ring while Core 1 producer might still write).
  - Read valid final TWAI status counters **after producer quiescence and before `twai_driver_uninstall()`**. Preserve non-timeout receive error state and handle `twai_get_status_info` failure as **unknown/unconfirmed**, NEVER zero (`OVL` rule: unsupported/unavailable != 0).
  - Reject oversized `DLC > 8` explicitly with recorded fault/counter reason (no silent truncation).
  - Bound `PumpAvailable` by count & time quantum so continuous bus traffic cannot starve `Stop` / `StatusPing` control polling. Add bounded host-loss watchdog; on write stall or timeout, transition cleanly and withhold clean terminal completion.
  - Preserve original dequeue `device_ticks`; if serialization or heartbeat ordering could reorder ticks across messages, record/flag timing uncertainty honestly instead of silently falsifying monotonic ticks without provenance.
- **Mandatory Positive & Negative Tests:**
  1. Late loss occurring during stop drain window.
  2. Unread driver queue frames before cutoff.
  3. `twai_get_status_info` returning error -> **no manufactured zero counters**, uncertain tail latched.
  4. Blocked/stalled USB sink during continuous high-rate feed -> control `Stop` still serviced within bounded quantum; explicit incomplete/overflow accounting.
  5. Out-of-order / non-monotonic tick handling test.
  6. `DLC == 9` classic CAN frame -> explicitly rejected/flagged, never truncated to 8 bytes.
  7. Worker fails to acknowledge stop within deadline -> fault latched, no stale worker reuse, no indefinite loop.
  8. Host disappearance mid-capture -> bounded watchdog stops capture safely without hanging forever.
  9. Normal clean shutdown reconciles 100% of admitted sequence numbers (`admitted == emitted + accounted_drops`).
- **Stop / Escalation Triggers:** Stop if `OVL-WIRE-1` binary payload format changes appear necessary without prior Owner review.

---

### Card `SB04` — Validate Bus Identity & Final Telemetry
- **Wave / Lane / Priority / Complexity:** Wave 5 · Lane 1 · **P0** · Medium
- **Branch / Worktree:** `task/sb04-bus-id-telemetry-validation` · `<WORKTREE_ROOT>/SB04`
- **Prerequisites & Base:** `SB03` merged to `main`.
- **Owned Paths (Write):** `src/OpenVehicleLab.Adapters.Wire/WireSessionValidator.cs`, `WireSessionOptions*`, `src/OpenVehicleLab.Cli/Commands/CanBenchAcquisitionWorkflow.cs`, `tests/OpenVehicleLab.Adapters.Wire.Tests/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB04.md`, `REVIEW.md` (`H3`), `contracts/WIRE.md`.
- **Technical Invariants & Pitfalls:**
  - Extend `WireSessionOptions` with expected `BusId` and strict passive bench profile requirements (`Hello`, `protocol_minor`, non-zero `boot_id`, passive capability flags).
  - Pass the actual requested `bus-id` from `CanBenchAcquisitionWorkflow` into validator options. Reject `bus 2` frames arriving under a `bus 1` session.
  - Validate `rx_missed_count`, `rx_overrun_count`, `dropped_ring_frames`, and `bus_error_count` **independently** for monotonicity — must catch `(rx_missed=4, rx_overrun=0) -> (rx_missed=0, rx_overrun=4)` resets (previously masked by summing!).
  - Require closing heartbeat telemetry aligned with terminal session counts under strict passive profile; deduplicate repeated cumulative `dropped_ring_frames` reports so a single ring drop is counted once, while recording unconfirmed/missing heartbeat intervals as unknown.
  - Treat any non-zero `bus_error_count` delta as an **experiment failure veto** (even if stored SQLite bytes pass CRC).
- **Mandatory Positive & Negative Tests:**
  1. Bus 2 frame under Bus 1 request -> rejected.
  2. `(4, 0) -> (0, 4)` counter reset between heartbeats -> caught as non-monotonic anomaly / veto.
  3. Missing closing heartbeat under strict passive profile -> refuses clean pass.
  4. Mixed synthetic/physical payload origin or boot-ID reset mid-run -> rejected.
  5. Trailing bytes after terminal frame or terminal/heartbeat count mismatch -> fails strict acceptance.
  6. Same `dropped_ring_frames = 3` repeated across two consecutive heartbeats -> counted **once** (`3`, not `6`).
  7. `bus_error_count > 0` with valid frame CRCs -> stored session remains inspectable/intact, **bench verdict fails**.
  8. Existing `OVL-WIRE-1` v1.0 tests remain 100% passing.
- **Stop / Escalation Triggers:** Stop if `Core` replay or SQLite schema requires modification.

---

### Card `SB08` — Share One Bounded Capture Workflow with Windows
- **Wave / Lane / Priority / Complexity:** Wave 6A · Lane 1 · **P1** · **High**
- **Branch / Worktree:** `task/sb08-shared-capture-workflow` · `<WORKTREE_ROOT>/SB08`
- **Prerequisites & Base:** `SB04`, `SB05`, `SB07` all merged to `main`.
- **Owned Paths (Write):** `src/OpenVehicleLab.Cli/Commands/CanBenchAcquisitionWorkflow.cs`, `src/OpenVehicleLab.Adapters.Wire/` (extracted shared workflow & typed start/stop/close owner), `src/OpenVehicleLab.Desktop/` (`AcquisitionMonitor*`, `CanFrameMonitor*`, `MainWindow*`), `tests/OpenVehicleLab.Adapters.Wire.Tests/`, `tests/OpenVehicleLab.Desktop.Tests/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB08.md`, `DATA_PATH.md`, `REVIEW.md` (`H3`, `H4`, `H5`), `Core` dependency rules.
- **Technical Invariants & Pitfalls:**
  - Eliminate duplication risk between CLI and WPF by lifting bounded capture workflow (stream orchestration, typed `Start`/`Stop`, close ownership, deadlines) into `OpenVehicleLab.Adapters.Wire`, keeping `Cli` purely for argument parsing and **keeping physical `SerialPort` construction strictly outside `Core`, `Desktop`, and replay**.
  - Wire Desktop Monitor state transitions per `DATA_PATH.md`: `Idle -> Starting -> Capturing -> Quiescing -> Draining -> Complete/Incomplete/Faulted` with explicit workspace/session selection and hard shutdown deadlines.
  - Coalesce provisional live UI updates with monotonic **generation IDs**, keep **confirmed SQLite commit cursor** visibly separate from live provisional counts, and reopen the **exact `(workspace, sessionId)`** after completion.
  - Keep physical acquire button disabled / policy-locked in WPF during `SB08` (fake duplex stream only).
- **Mandatory Positive & Negative Tests:**
  1. Fragmented `Start`/`Stop` control replies across odd byte boundaries.
  2. Cancellation before first wire read completes.
  3. Duplicate `Stop` clicks/commands -> single `Stop` sent at most.
  4. Simulated unplug mid-record -> bounded abort, committed prefix preserved, unknown tail explicit.
  5. Stalled SQLite writer + workspace switch mid-run -> no callback mutates the replacement session, no silent `Complete`, no leaked transport after deadline.
  6. Architecture test confirms `Core` & replay remain 100% free of serial/adapter types.
- **Stop / Escalation Triggers:** **Hard stop** if wiring `Adapters.Wire` into `Desktop` causes `System.IO.Ports` to become reachable from `Core` or replay tests.

---

### Card `SB09` — Decode One Documented Synthetic Sequence Signal
- **Wave / Lane / Priority / Complexity:** Wave 2 · Lane 2 · **P2** · Medium
- **Branch / Worktree:** `task/sb09-can-sequence-decoder` · `<WORKTREE_ROOT>/SB09`
- **Prerequisites & Base:** Wave 0 `<BASE_SHA>` (already includes `SB07`).
- **Owned Paths (Write):** `src/OpenVehicleLab.Core/Diagnostics/CanFrameProjection*.cs`, `tests/OpenVehicleLab.Core.Tests/`, `tests/OpenVehicleLab.Storage.Tests/CanFrameProjectionSqliteTests.cs`, minimal read-only projection column/binding in `src/OpenVehicleLab.Desktop/CanFrameViewModel.cs` / `CanFrameMonitor.xaml*` (no Monitor lifecycle edits).
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB09.md`, `firmware/esp32_bench_can_generator/main/app_main.cpp`, `DATA_PATH.md` (§"Three kinds of readings" item 2), `REVIEW.md` (`H5`).
- **Technical Invariants & Pitfalls:**
  - Define **one fixture-only decoder** matching the bench generator's standard CAN ID (`0x100` — verify exact ID in `firmware/esp32_bench_can_generator/main/app_main.cpp`) and 8-byte layout: bytes `0–1` unsigned little-endian modulo `65536` (`count`).
  - **Mandatory strict preconditions:** Must require explicit synthetic fixture context (never apply to arbitrary physical/vehicle recordings without applicable definition), standard 11-bit ID (never extended `0x100`), non-RTR, exact `DLC == 8`, and record definition ID + version + exact source row append index.
  - Detect sequence discontinuities as explicit interpretation observations independent of wire/device loss counters (and without erasing raw frame evidence or mutating the raw evidence digest).
- **Mandatory Positive & Negative Tests:**
  1. Valid sequence wrap `FE FF -> FF FF -> 00 00` decodes `65534 -> 65535 -> 0` cleanly.
  2. Sequence gap (`100 -> 105`) flagged explicitly as discontinuity observation while preserving raw rows.
  3. Extended ID `0x100` (IDE=1), `RTR=1`, wrong `DLC` (`DLC=4`), wrong/non-synthetic source context, and the 3-byte extended OBD-like frame (`03 41 0C xx`) all produce **no decoded count / no RPM** (never `0`).
  4. Reinterpreting session leaves SQLite **raw evidence SHA-256 digest unchanged**.
- **Stop / Escalation Triggers:** Stop if `firmware/esp32_bench_can_generator` needs functional firmware edits vs read-only verification.

---

### Card `SB10` — Prove End-to-End Behaviour Under Load
- **Wave / Lane / Priority / Complexity:** Wave 6B · Lane 1 · **P1** · Medium
- **Branch / Worktree:** `task/sb10-load-burst-soak-validation` · `<WORKTREE_ROOT>/SB10`
- **Prerequisites & Base:** `SB08` and `SB09` merged to `main`.
- **Owned Paths (Write):** `tests/OpenVehicleLab.Adapters.Wire.Tests/PassiveCanWireSessionTests.cs` (and load helpers), `tests/OpenVehicleLab.Desktop.Tests/`, benchmark/verification docs under `docs/hardware/single-bus/` or `docs/implementation/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB10.md`, `DATA_PATH.md` (§"Firmware and USB" byte sizing), `REVIEW.md` (`H6`).
- **Technical Invariants & Pitfalls:**
  - Build a deterministic duplex fake stream and an **independent sequence ledger** checking every single sequence number.
  - Four mandatory reproducible synthetic profiles (tag heavy 1-hour soak appropriately as `[Explicit]` or bounded CI-safe + documented `[Explicit]` full soak per repo NUnit conventions so `verify-all.ps1` default runs stay deterministic):
    1. Nominal sustained: `60 s @ 200 frames/s` = **12,000 frames**, **0 loss**.
    2. High-rate burst: `2 s @ 2,000 frames/s` = **4,000 frames**, **0 loss**.
    3. Slow-sink & forced-disconnect stress runs.
    4. Bounded 1-hour synthetic soak with enforced disk quota (explicit benchmark profile).
  - Measure and report **actual observed distributions** (`p50`, `p95`, `p99`, max, managed allocations, peak queue depth, CPU, stop latency, commit latency) plus exact test machine hardware/OS details. Targets from spec: **p95 UI dispatch < 150 ms**, **clean stop < 3 s**, overload loss 100% accounted or explicitly marked unknown. Reopen SQLite and reconcile every row & gap.
- **Mandatory Positive & Negative Tests:** Nominal 12k == 0 loss; burst 4k == 0 loss; slow sink accounts for backpressure/drops truthfully without hanging Stop; forced disconnect preserves prefix + unknown tail.
- **Stop / Escalation Triggers:** If measurements reveal an upstream `Adapters.Wire` or `Desktop` bottleneck breaching `3 s` stop or `150 ms` UI dispatch, document exact defect and escalate before altering production source outside owned test files.

---

### Card `SB11` — Review Protected One-Channel Vehicle Design (Paper Only)
- **Wave / Lane / Priority / Complexity:** Wave 3 · Lane 3 · **P0 (Safety)** · High
- **Branch / Worktree:** `task/sb11-g2-protected-design-draft` · `<WORKTREE_ROOT>/SB11`
- **Prerequisites & Base:** Wave 0 `<BASE_SHA>`.
- **Owned Paths (Write):** `docs/hardware/single-bus/SAFETY_CASE.md` and companion draft evaluation tables under `docs/hardware/single-bus/` (no source code, no gate approval).
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB11.md`, `HANDOFF.md`, `SAFETY.md`, §2.4 of this plan (CAN Pal rev A schematic), [Adafruit CAN Pal pinouts](https://learn.adafruit.com/adafruit-can-pal/pinouts).
- **Technical Invariants & Pitfalls:**
  - Compare: (A) retaining Adafruit CAN Pal (`TJA1051T/3`) **behind an isolated bus-side front end**, (B) isolated receive-only opto/digital isolator front end, and (C) integrated isolated CAN transceiver (`ISO1042` / `ADM3055E` class) against a single quantitative hazard table.
  - Explicitly document CAN Pal rev A findings from Image 5: shared `GND`, missing automotive TVS/ESD (`NUP2105L` class comparison), missing +12 V load-dump survival, and accessible `SW2` termination hazard.
  - Every hazard row MUST require: numerical electrical limit, verification method, and named **human electrical reviewer role** (status: **`OUTSTANDING — HUMAN REVIEW REQUIRED`**).
  - Never invent UK 2011 Lexus IS250 wiring/DLC pinout facts; cite unauthorized/absent vehicle EWD (`OVL-009`) explicitly as blocking `G2`.
- **Mandatory Tabletop Tests:** Missing EWD, accessible termination switch, missing isolation proof, or unverified TX inhibit path must evaluate to **BLOCKED** for `G2`. Zero physical tests performed.

---

### Card `SB12` — Prepare Bounded `G1` Decision Packet (Paper Only)
- **Wave / Lane / Priority / Complexity:** Wave 7 · Lane 1 · **P1** · Medium
- **Branch / Worktree:** `task/sb12-g1-decision-packet` · `<WORKTREE_ROOT>/SB12`
- **Prerequisites & Base:** `SB06` and `SB10` merged to `main`.
- **Owned Paths (Write):** `docs/tasks/OVL-007-G1-BENCH-CHECKPOINT.md`, `docs/hardware/single-bus/SAFETY_CASE.md` (draft G1 packet sections only; **all signatures/status columns blank / `DRAFT` / `OUTSTANDING`**).
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB12.md`, `tools/flash-bench.ps1`, `tools/artifact-policy.ps1`, `docs/hardware/G1_STAGED_APPROVALS_PROPOSAL.md`.
- **Technical Invariants & Pitfalls:**
  - Map every checkpoint item (#1–#16) to: stage (`identify` -> `backup` -> `write` -> `bench-observe`), required prerequisites, exact instrument/equipment, expected artifact (including logic analyzer/oscilloscope topology for Item 12 independent TX silence proof), and named reviewer role.
  - Explicitly handle the owner's single-CAN-Pal / dual-ESP32 inventory constraint (specify exact Node B transceiver / alternate traffic source requirement and require explicit checkpoint update if hardware topology changes).
  - Define exact run stop-rules, loss/timeout thresholds, unsuccessful-run incident template, and evidence custody (non-Git local storage). **Never declare `G1` passed.**
- **Mandatory Tabletop Tests:** Tabletop failure verification for: missing independent observer, mismatched firmware SHA-256, mid-run USB unplug, and unverified Node B -> each yields **BLOCKED**.

---

### Card `SB13` — Specify Passive Vehicle Acceptance & Comparison (Paper Only)
- **Wave / Lane / Priority / Complexity:** Wave 7 · Lane 2 · **P2** · Medium
- **Branch / Worktree:** `task/sb13-g2-acceptance-spec` · `<WORKTREE_ROOT>/SB13`
- **Prerequisites & Base:** `SB11` and `SB12` complete.
- **Owned Paths (Write):** `docs/ROADMAP.md` (`OVL-009` & `OVL-010` sections only), local applicability dossier template under `docs/hardware/single-bus/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB13.md`, `DATA_PATH.md`, `PUBLICATION.md`.
- **Technical Invariants & Pitfalls:**
  - Enforce hard prerequisites before any `G2` proposal: accepted `G1` evidence + bench requalification of the **exact protected unit** + independent electrical approval + private local applicability verification (`OVL-009`).
  - Specify stationary observation window, reference scan-tool alignment uncertainty, byte/count matching rules, missing-definition raw-only mode, and strict zero-PII/zero-VIN privacy boundary.
- **Mandatory Tabletop Tests:** Quiet CAN bus (0 useful broadcasts = valid inconclusive raw result, no fabricated values), mixed 11/29-bit ID widths, missing definition, unaligned reference clock -> each yields honest `Inconclusive` or `Raw-Only`.

---

### Card `SB15` — Compose Windows USB Endpoint Under Closed Policy
- **Wave / Lane / Priority / Complexity:** Wave 6B · Lane 2 · **P1** · Medium
- **Branch / Worktree:** `task/sb15-closed-policy-usb-lease` · `<WORKTREE_ROOT>/SB15`
- **Prerequisites & Base:** `SB08` and `SB06` merged to `main`.
- **Owned Paths (Write):** Desktop composition root (`src/OpenVehicleLab.Desktop/`), shared closed-policy endpoint lease & Windows PnP selector boundary (`Adapters.Wire` / shared host boundary after architectural dependency check — keeping `Cli` and `Desktop` using one implementation), `tests/OpenVehicleLab.Adapters.Wire.Tests/`, `tests/OpenVehicleLab.Desktop.Tests/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB15.md`, `REVIEW.md` (`H4`), `SB05` implementation (`OpenAuthorizer`, `SetupApiPortReader`, `PresentEndpointMapper`).
- **Technical Invariants & Pitfalls:**
  - Check existing Desktop architecture dependency tests (`Core` & replay must never reference serial/transport types) before sharing Windows endpoint ownership cleanly between `Cli` and `Desktop`.
  - Immutable local endpoint descriptor: `(role, deviceInstance, interface, currentPort, generation)`. Present-only read-only PnP selector behind fakeable boundary; re-resolve immediately before open. Fail closed on port-swap mismatch, duplicate instance, `CH343` UART bridge (`USB1`), missing serial number, expired grant, or missing profile. **Never probe an unknown endpoint by sending identification bytes.**
  - Session-scoped mutual-exclusion lease preventing simultaneous `Cli` + `Desktop` capture on one endpoint; ordinary builds stay locked; only an approved bench/G1 profile delegates to the reviewed factory.
  - Wire manual `Start`, `Stop`, device removal, system suspend, and window close to shared workflow; if `Close` fails to unblock a blocked read within deadline, retain quarantined faulted ownership so endpoint cannot be reused quietly.
- **Mandatory Positive & Negative Tests:**
  1. Port swapped to a different device sharing the same COM number between selection and `Start` -> **0 opens**, rejected.
  2. Concurrent `Cli` + `Desktop` lease attempts -> at most 1 simulated lease granted.
  3. Stale input bytes, partial reads, write timeout, removal, blocked read -> honest incomplete state, no second `Start`, released or explicitly quarantined handle, no stale callbacks.
  4. Replay & denied profiles construct **0 physical objects**.
  5. Document explicitly in handover that real Windows USB CDC/JTAG close & re-enumeration still require physical `G1` proof.

---

### Card `SB17` — Preserve Simulated Exchange Context & Quality
- **Wave / Lane / Priority / Complexity:** Wave 2 · Lane 2 · **P2** · Medium
- **Branch / Worktree:** `task/sb17-elm-exchange-context` · `<WORKTREE_ROOT>/SB17`
- **Prerequisites & Base:** Wave 0 `<BASE_SHA>` (already includes PR #40, PR #41, `ADR 0003`, `SB14`).
- **Owned Paths (Write):** `src/OpenVehicleLab.Core/Diagnostics/ElmAcquisitionSession.cs`, `src/OpenVehicleLab.Core/Diagnostics/ElmObservationSource.cs`, `tests/OpenVehicleLab.Core.Tests/`, `tests/OpenVehicleLab.Storage.Tests/ElmEvidenceRecordingTests.cs`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB17.md`, `docs/adr/0003-rt1-exchange-timing-and-partial-adapter-errors.md`, `HANDOFF.md` (§"PR #40 and #41 compatibility").
- **Technical Invariants & Pitfalls:**
  - Verify `DiagnosticSessionReplay` default exclusion of `PartialWithAdapterError` and explicit opt-in (`includePartialAdapterErrors: false` default) before writing production code.
  - Reuse PR #41 `EvidenceEvent` and `RecordKind.EvidenceRecord` for failed exchanges and discovery evidence so `CommittedObservationCount` stays untouched.
  - Project immutable exchange results carrying: `ResponderId` (named or `__anon_xxxx`), operation, `t2` (write complete), `t4` (reply complete), nominal `t4` + half-width `(t4 - t2) / 2`, quality/status (`PartialWithAdapterError` never promoted to `Ok`), raw context, and optional committed append reference (`null` when unpersisted — never fabricated).
  - Reject backward clock intervals (`t4 < t2`) and invalidate pending replies cleanly on cancellation.
- **Mandatory Positive & Negative Tests:**
  1. Virtual clock `t2 = 0`, `t4 = 400 ms` -> nominal `400 ms`, half-width `200 ms`, zero wall-clock sleeps.
  2. Valid data + adapter error token -> `PartialWithAdapterError` preserved, excluded by default replay analysis, included only via explicit opt-in, never promoted to `Ok`.
  3. Anonymous duplicate headerless lines (`__anon_0000`, `__anon_0001`), cancellation mid-exchange, late response after timeout, and discovery/error transcripts -> zero invented append indices, zero `CommittedObservationCount` inflation.
- **Stop / Escalation Triggers:** **Hard stop** if preserving any required metadata appears to require changing `OVL-WIRE-1`, SQLite schema, or adding `ovl.obd.raw.v2`.

---

### Card `SB18` — Display Synthetic RPM & Coolant by ECU in Windows
- **Wave / Lane / Priority / Complexity:** Wave 3 · Lane 2 · **P2** · Medium
- **Branch / Worktree:** `task/sb18-per-ecu-monitor-ui` · `<WORKTREE_ROOT>/SB18`
- **Prerequisites & Base:** `SB07` and `SB17` merged to `main`.
- **Owned Paths (Write):** `src/OpenVehicleLab.Core/Diagnostics/ParameterCapabilityView.cs`, `src/OpenVehicleLab.Desktop/Acquisition/MeasurementChannelKey.cs`, `src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml*`, `tests/OpenVehicleLab.Desktop.Tests/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB18.md`, `HANDOFF.md` (§"Synthetic test matrix"), `DATA_PATH.md`, `ADR 0003`.
- **Technical Invariants & Pitfalls:**
  - Never collapse two ECUs responding to the same PID (e.g., `0x7E8` Engine ECM vs `0x7E9` TCM) onto one PID row. Key UI channels by `(ResponderId, SignalChannelId / operation)` via `MeasurementChannelKey` + `ParameterCapabilityView`.
  - Display: decoded value, engineering units, freshness age, quality/status (`Ok`, `PartialWithAdapterError`, `Unsupported`, `Timeout`, `Conflict`), source (`Synthetic` / `Replay`), and `Provisional` vs `Committed` append reference state.
  - Enable evidence navigation **only** when a real committed append reference exists; cancel pending work on session switch and reject stale dispatcher callbacks via generation checks. On replay of v1 records missing timing metadata, display metadata as `Unavailable` (never `0`).
- **Mandatory Positive & Negative Tests:**
  1. `41 0C 0F A0` -> `1,000 rpm`; `41 05 7D` -> `85 °C`.
  2. Legitimate `0 rpm` (`41 0C 00 00`) stays valid `0 rpm`, distinct from `Timeout` / `Unsupported` / `Unavailable`.
  3. Two ECUs answering same PID (plus `ECU A supported` vs `ECU B unsupported` conflict) -> separate rows, zero silent merge.
  4. Advancing virtual clock marks unrefreshed row `Stale`; failed reply never overwrites prior state with `0`; session switch clears/refuses stale labels; zero physical adapter types constructed.

---

### Card `SB19` — Verify Synthetic Fault & Freeze-Frame Attribution
- **Wave / Lane / Priority / Complexity:** Wave 4 · Lane 2 · **P2** · Medium
- **Branch / Worktree:** `task/sb19-fault-freeze-frame-attribution` · `<WORKTREE_ROOT>/SB19`
- **Prerequisites & Base:** `SB18` merged to `main`.
- **Owned Paths (Write):** `src/OpenVehicleLab.Core/Diagnostics/OfflineDiagnosticInvestigator.cs`, Desktop fault investigation views under `src/OpenVehicleLab.Desktop/`, synthetic fault fixtures & `tests/OpenVehicleLab.Core.Tests/` / `tests/OpenVehicleLab.Desktop.Tests/`.
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB19.md`, `HANDOFF.md`, `ARCHITECTURE.md`.
- **Technical Invariants & Pitfalls:**
  - Matching DTC string alone does **not** prove which ECU logged it or bind a freeze frame across ECUs. Attribution key must retain `(Namespace/Service, ResponderId, DtcCode, StatusCategory [Stored|Pending|Permanent], FrameNumber, AppendIndex)`.
  - Support scenarios where `ECU A` and `ECU B` report the exact same DTC (`P0301`), `ECU A` has freeze frame 0 while `ECU B`'s freeze frame is unavailable or malformed/timed-out.
  - Keep unconfirmed diagnostic hypotheses explicitly unconfirmed; zero write / zero DTC-clear paths.
- **Mandatory Positive & Negative Tests:**
  1. Identical DTC on `ECU A` and `ECU B`: freeze frame linked strictly to `ECU A` only; `ECU B` shows unavailable/incomplete explicitly.
  2. Stored, Pending, and Permanent statuses kept distinct per ECU.
  3. Timeout / malformed freeze-frame response -> **no zero-value PID substitution**, **no implied absence of fault**, zero write/clear operations; reopen SQLite session and verify exact source append references match.

---

### Card `SB20` — Review Active Reader Architecture & Limits (Paper Only)
- **Wave / Lane / Priority / Complexity:** Wave 5 · Lane 2 · **P1 (Safety)** · Medium
- **Branch / Worktree:** `task/sb20-active-reader-architecture-review` · `<WORKTREE_ROOT>/SB20`
- **Prerequisites & Base:** `SB11` and `SB19` merged to `main`.
- **Owned Paths (Write):** `docs/hardware/single-bus/SAFETY_CASE.md` + one **proposed** ADR draft under `docs/adr/` (`Status: Proposed — Not Accepted`). (**Forbidden:** firmware code edits, modifying `tools/check-no-tx.ps1`, gate/ADR acceptance.)
- **Read-Only Refs:** `docs/hardware/single-bus/tasks/SB20.md`, `DATA_PATH.md` (§"Active design boundary"), `HANDOFF.md`, `docs/hardware/single-bus/tasks/SB14.md`.
- **Technical Invariants & Pitfalls:**
  - Compare a separate dedicated active single-transceiver ESP32-S3 diagnostic target (keeping `esp32s3_passive_can` permanently TX-incapable!) against a reputable commercial read-only OBD interface (`G3`).
  - Specify hard active limits: 1 outstanding request at a time, documented Service `01`/`02`/`03`/`07`/`0A` single-frame allowlist only (no DTC clear `04`, no coding/write/security `27`/`2E`/`31`), physical enable interlock, independent host + device ceiling timers, immediate abort on bus error or host loss, and manual re-arm only. Keep pending/unverified protocol limits explicitly `Unknown`.
- **Mandatory Tabletop Tests:** Verify packet blocks on: unknown protocol, undocumented rate/bus-load limits, invalid device/ECU identity, unsafe/write service opcode, missing commercial reference baseline, or failed stop cutoff. Signatures remain blank.

---

## 9. Mechanical Safety Envelope, Denylist & Diff-Gate Specification

### 9.1 Mandatory Safety Preamble (Inject Verbatim at Top of Every Agent Prompt)

```text
MANDATORY SAFETY & SCOPE PREAMBLE (NON-NEGOTIABLE):
Offline and synthetic only. Do not open, enumerate-by-open, or write any physical serial port.
Do not run esptool, idf.py flash, idf.py monitor, idf.py erase_flash, or any command targeting hardware.
Do not change any gate status (G0-G5), checkpoint approval/signature cell, or ADR Status line.
Do not add any CAN TX path, generic Send(byte[]) interface, or physical adapter composition in Core/Replay.
Do not modify OVL-WIRE-1, OVL-CAPTURE-CONTROL-2, or SQLite storage schemas; STOP and escalate if your task appears to need a format or contract change.
Use synthetic fixtures only; never include real captures, VINs, local Windows user/workspace paths, or personal email addresses.
Edit ONLY paths explicitly authorized in your task's Allowed Write Paths list, implement ONLY your assigned SB ID, and STOP cleanly at handover.
```

### 9.2 Command & Edit Guardrails

1. **Prohibited Commands (Agent Tool Denylist / Hook Pattern):**
   - `esptool`, `esptool.py`, `python -m esptool`
   - `idf.py` combined with `flash`, `monitor`, `erase`, `app-flash`, `bootloader-flash`
   - `python -m serial`, `mode COM*`, `plink`, `putty`, `[System.IO.Ports.SerialPort]`
   - `docker run` containing `--device` or `--privileged`
   - `git merge`, `git push --force`, `gh pr merge`, `gh repo` visibility/settings changes
2. **Protected-Path Edit Guard:**
   - Sign-off/status tables inside `docs/tasks/*CHECKPOINT*.md` -> **prohibited for all code agents** (only `SB12` drafts checkpoint text with blank/OUTSTANDING statuses).
   - Gate-status lines inside `docs/SAFETY.md` -> **prohibited for all agents**.
   - `tools/check-no-tx.ps1` -> writable **ONLY by `SB01`**.

### 9.3 Automated Auditor Diff-Gate Script (`git diff <BASE_SHA>..HEAD`)

Before any task advances to Independent Review, `ovl-auditor` runs and verifies every line below passes:

```powershell
# 1. File ownership check against the task's exact allowlist
git diff --name-only <BASE_SHA>..HEAD

# 2. Passive no-TX static guard + self-test (must both exit 0)
pwsh -NoProfile -File tools/check-no-tx.ps1
pwsh -NoProfile -File tools/check-no-tx.ps1 -SelfTest

# 3. Flash tooling self-test (zero hardware/esptool invocation)
pwsh -NoProfile -File tools/flash-bench.ps1 -SelfTest

# 4. Diff scan for forbidden symbols, serial port leakage, privacy leaks, and binary DBs
$diff = git diff <BASE_SHA>..HEAD
# Inspect added lines ('^\+[^+]') for:
# - SerialPort / System.IO.Ports outside SB15 reviewed boundary
# - twai_transmit / TWAI_MODE_NORMAL / TWAI_MODE_NO_ACK / twai_initiate_recovery in passive firmware
# - Literal paths matching [A-Za-z]:\\(Users|Programming)\\ (unless already in historical tests with temp names)
# - Personal email addresses matching [A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}
# - 17-char VIN patterns outside synthetic golden vectors
# - Added binary .db or .sqlite files outside fixtures/
```

Any single violation = immediate **FAIL (`SafetyHalted`)** — branch is quarantined and reported to Supervisor/Owner without proceeding to review.

---

## 10. Standardized Supervisor Verification Protocol & Flake Policy

### 10.1 Serial Verification Sequence (Run by Supervisor Alone per Worktree)

Inside `<WORKTREE_ROOT>/SBnn` (with **zero** other `dotnet test`, CMake, or Docker builds running concurrently):

```powershell
Set-Location <WORKTREE_ROOT>/SBnn

# Step 1: Locked NuGet restore & Release build (warnings/errors visible, no lingering build servers)
dotnet restore OpenVehicleLab.slnx --locked-mode --disable-build-servers -m:1
dotnet build OpenVehicleLab.slnx -c Release --no-restore --disable-build-servers -m:1

# Step 2: Native C++20/17 producer + unit tests
# Note: On Windows, Ninja/Debug can fail with MSVC C1902 (mspdbsrv PDB daemon in restricted shells);
# build Release via Visual Studio generator (or tools/build-native-fixtures.ps1) cleanly into an ignored dir:
pwsh -NoProfile -File tools/build-native-fixtures.ps1
# Also run CMake/CTest on firmware/app/capture in Release if touched (SB02/SB03):
# cmake -S firmware/app/capture -B firmware/app/capture/build/verify -G "Visual Studio 17 2022" -A x64
# cmake --build firmware/app/capture/build/verify --config Release
# ctest --test-dir firmware/app/capture/build/verify -C Release --output-on-failure

# Step 3: Full solution verification & Python native oracles & WPF smoke
pwsh -NoProfile -File tools/verify-all.ps1 -Strict

# Step 4: Security & passive-safety guards
pwsh -NoProfile -File tools/check-no-tx.ps1
pwsh -NoProfile -File tools/check-no-tx.ps1 -SelfTest
pwsh -NoProfile -File tools/flash-bench.ps1 -SelfTest
```

### 10.2 Additional Mandatory Firmware Verification (`SB01`, `SB02`, `SB03` Only)

Run offline with the local `v5.2.7` toolchain, no device attached, output outside the source tree:

```powershell
. <IDF_PATH>\export.ps1
$env:IDF_COMPONENT_MANAGER = '0'
Set-Location <WORKTREE_ROOT>\SBnn\firmware\esp32s3_passive_can
idf.py -B <BUILD_DIR> -D SDKCONFIG=<BUILD_DIR>/sdkconfig set-target esp32s3 build
xtensa-esp32s3-elf-nm <BUILD_DIR>/ovl_esp32s3_passive_can.elf | Select-String 'twai_transmit|twai_initiate_recovery'
```

Supervisor records:
- Clean exit code (`0`) and warning count inside `main/` and `capture` component.
- Proof that `grep -E 'twai_transmit|twai_initiate_recovery'` returned **0 lines**.
- `SHA-256` digests of `bootloader.bin`, `partition-table.bin`, and app `.bin` (informational build record; not a hardware flash grant).

### 10.3 Strict Flake Register & Single-Rerun Rule

- If a test fails during verification, Supervisor reruns **that single test fixture in isolation once** (serial CPU, no background suites).
- **Passes cleanly on isolated rerun:** Log in the **Flake Register** with root-cause evidence (known load-sensitive items: `ReplyObservationTickIsSampledAfterTheSlowReplyArrives` [200 ms real-time budget] and multi-process `AtomicLockedJsonFile` contention).
- **Fails on isolated rerun:** Classify as a **confirmed defect**. Never disable, skip, weaken timing tolerances artificially, or delete a failing assertion to turn CI green.

---

## 11. Diff-First Independent Review & Bounded Fix-Loop Protocol

### 11.1 Two-Pass Anti-Anchoring Review

1. **Pass 1 (Blind to narrative):** Provide the fresh `ovl-reviewer` ONLY:
   - `docs/hardware/single-bus/tasks/SBnn.md`
   - Applicable ADRs / contracts / `DATA_PATH.md` / `HANDOFF.md`
   - Exact diff: `git diff <BASE_SHA>..HEAD` (generated in `<WORKTREE_ROOT>/SBnn`)
   - Output: Findings ranked `Blocker`, `Major`, `Minor`, `Question` with exact `file:line`, trigger scenario, and minimal fix.
2. **Pass 2 (Reconciliation):** Now give the Reviewer the Implementer's 9-section handover and the Supervisor's actual verification log to check for overstated claims, missing negative test cases from `SBnn.md`, or omitted residual risks.

### 11.2 Bounded Fix Loop (Max 2 Rounds)

- **Zero `Blocker` and zero `Major`:** Task advances to `ReadyForOwner` packet.
- **Any `Blocker` or `Major`:** Return findings to the **same** Implementer worktree (`SBnn`) to add **new fix commit(s)** (no `git commit --amend`, no `git rebase`, no `git push --force`), then rerun Supervisor serial Verification (§10) + Auditor (§9.3) + Reviewer check.
- **Hard ceiling = 2 fix rounds.** If any `Blocker` or `Major` remains open after Fix Round 2, **halt execution immediately** and escalate the full diff + open findings to the Owner.
- **Governance boundary:** Multi-agent review verifies software engineering quality only; it **never** substitutes for qualified **human** electrical/safety review on `SB11`, `SB12`, `SB13`, `SB20`, or physical gates `G1`–`G5`.

---

## 12. Ready-to-Use Dispatch Prompt Templates

### Template A — Implementer Dispatch (`SB01`–`SB04`, `SB08`–`SB10`, `SB15`, `SB17`–`SB19`)

```text
<INSERT §9.1 MANDATORY SAFETY & SCOPE PREAMBLE VERBATIM>

ROLE: You are the scoped Implementer for OpenVehicleLab task <SB_ID>.
WORKTREE & BRANCH (exclusive to you):
- Worktree: <WORKTREE_ROOT>/<SB_ID>
- Branch: <BRANCH_NAME>
- Base SHA: <BASE_SHA> (verify `git rev-parse HEAD` matches before editing; do NOT rebase or merge)

ALLOWED WRITE PATHS (strictly limited to):
<LIST EXACT OWNED FILES / DIRECTORIES FROM §8 CARD>

FORBIDDEN WRITE PATHS (touching any of these fails the audit immediately):
- All other SB tasks' hotspot files
- `tools/check-no-tx.ps1` (unless you are SB01)
- `docs/SAFETY.md` gate statuses and `docs/tasks/*CHECKPOINT*.md` approvals

REQUIRED READING:
1. `AGENTS.md`, `docs/SAFETY.md`, `docs/hardware/single-bus/DATA_PATH.md`, `HANDOFF.md`, `REVIEW.md`
2. Applicable contracts/ADRs: <WIRE.md / CAPTURE_CONTROL_V2.md / ADR 0003>
3. Your exact task specification verbatim below:
<PASTE FULL CONTENTS OF docs/hardware/single-bus/tasks/<SB_ID>.md>

SPECIFIC TECHNICAL INVARIANTS FOR THIS TASK:
<PASTE INVARIANTS & MANDATORY TESTS FROM §8 CARD>

REQUIRED WORKFLOW:
1. Inspect `git status -sb`, SDK version, and prerequisite files first. Stop if any prerequisite is missing.
2. Write failing regression/negative tests first where applicable, implement the minimal clean slice, run relevant local checks, and commit coherent commit(s) on `<BRANCH_NAME>`.
3. STOP cleanly after committing. Do NOT push, open PRs, merge to main, or start the next SB task.

MANDATORY 9-SECTION HANDOVER OUTPUT (missing any section rejects handover):
1. Task ID & Title
2. Base Commit SHA & Final Commit SHA (plus `git status -sb`)
3. Exact Changed Paths
4. Key Engineering Decisions & Rejected Alternatives
5. Exact Commands Run & Actual Observed Results (pass/fail/skipped counts)
6. Negative & Fault-Injection Tests Verified
7. Privacy & Safety Scan Self-Check (`no private paths, no emails, no VINs, no serial/TX paths`)
8. Unresolved Risks, Contract Questions & Unrun Checks (e.g., physical hardware checks)
9. Stop Confirmation & Next Proposed Task
```

### Template B — Paper Drafter Dispatch (`SB11`, `SB12`, `SB13`, `SB20`)

```text
<INSERT §9.1 MANDATORY SAFETY & SCOPE PREAMBLE VERBATIM>

ROLE: You are the scoped Documentation & Safety Case Drafter for <SB_ID> (PAPER ONLY).
WORKTREE & BRANCH: <WORKTREE_ROOT>/<SB_ID> on <BRANCH_NAME> from <BASE_SHA>.
ALLOWED WRITE PATHS: <EXACT MARKDOWN FILES FROM §8 CARD ONLY>
FORBIDDEN: Any `.cs`, `.cpp`, `.hpp`, `.xaml`, `.ps1`, `.py`, `.csproj` source edits; changing any gate status; filling in any human signature/approval cell.

TASK BRIEF:
<PASTE FULL CONTENTS OF docs/hardware/single-bus/tasks/<SB_ID>.md>

STRICT EVIDENCE RULES:
- Leave every human approval / reviewer signature column strictly BLANK (`OUTSTANDING — HUMAN REVIEW REQUIRED` / `NOT GIVEN`).
- Separate Verified Code Facts vs Owner-Supplied Schematic Facts (§2 of Harness Plan) vs Unverified Assumptions.
- Verify every tabletop blocking scenario listed in the task spec.
- Commit docs on `<BRANCH_NAME>`, verify zero private paths/emails/VINs, output 9-section handover, and STOP.
```

### Template C — Diff-First Independent Reviewer (`ovl-reviewer`)

```text
ROLE: Independent Read-Only Code & Safety Reviewer (FRESH CONTEXT — DO NOT EDIT ANY FILES).
TASK UNDER REVIEW: <SB_ID> · Branch: <BRANCH_NAME> · Base: <BASE_SHA>

PASS 1 INPUTS (read FIRST, before any implementer summary):
1. `AGENTS.md`, `docs/SAFETY.md`, `docs/adr/0002-offline-engine.md`, `docs/adr/0003-rt1-exchange-timing-and-partial-adapter-errors.md`
2. Task spec: `docs/hardware/single-bus/tasks/<SB_ID>.md` + relevant `DATA_PATH.md` / `HANDOFF.md` / `REVIEW.md`
3. Full diff: `git diff <BASE_SHA>..HEAD` and full contents of modified files

Audit rigorously for: dependency boundary leaks, unsupported-as-zero substitution, missing negative tests, concurrency/lifecycle races, unbounded queues/retries, clock/unit confusion, silent exception swallowing, unrequested format/contract drift, privacy/safety leaks, and hotspot violations.

OUTPUT FORMAT:
Classify every finding strictly as `Blocker | Major | Minor | Question` with:
- Exact file path and line number(s)
- Reproduction or failure path
- Minimal concrete fix required
Explicitly state verified facts vs unverified assumptions. Note that agent review does not replace human owner/electrical approval.
(Supervisor supplies Implementer handover & verification logs in Pass 2 only after you submit Pass 1.)
```

### Template D — Safety & Privacy Auditor (`ovl-auditor`)

```text
ROLE: Read-Only Mechanical Safety & Privacy Diff-Gate Auditor for <SB_ID> (<BRANCH_NAME> vs <BASE_SHA>).
Run zero edits and zero hardware commands. Check `git diff <BASE_SHA>..HEAD` against every rule:
1. Changed files subset-match exact Allowed Write Paths for <SB_ID>? (Fail on any unapproved path or unauthorized `check-no-tx.ps1` / `SAFETY.md` / checkpoint sign-off edit.)
2. `tools/check-no-tx.ps1` and `-SelfTest` both exit 0?
3. Zero new `System.IO.Ports` / `SerialPort` outside reviewed adapter (`SB15` boundary)?
4. Zero `twai_transmit*`, `TWAI_MODE_NORMAL`, `TWAI_MODE_NO_ACK`, `twai_initiate_recovery`, `twai_reconfigure_alerts` in `firmware/esp32s3_passive_can/`?
5. Zero added local host paths (`<drive>:\Users\...` or workspace root paths), personal email addresses, real VINs, or binary `.db`/`.sqlite` files?
6. Replay still constructs zero physical adapters?
Return strict `PASS` or `FAIL` table with exact line matches.
```

---

## 13. Owner Authorization Ledger, Wave Tracker & Packet Template

### 13.1 Owner Authorization Ledger (Maintained by Supervisor — Never Self-Granted)

| SB ID | Owner Exact Authorization Quote | Date (UTC) | Authorized Scope (`Implement` / `Push+PR`) | Base SHA | Current Lifecycle State |
|---|---|---|---|---|---|
| `Wave 0` | *Awaiting owner confirmation* | — | `Reconcile abe6276 + b256f5d` | `abe6276` / `b256f5d` | `Proposed` |
| `SB01` | *Awaiting owner confirmation (`GPIO11` + `v5.2.7`)* | — | — | — | `Proposed` |
| `SB09` | *Awaiting owner confirmation* | — | — | — | `Proposed` |
| `SB17` | *Awaiting owner confirmation* | — | — | — | `Proposed` |

### 13.2 Full Wave Progress Tracker (`SB01`–`SB20`)

| SB ID | Wave | Lane | Prio | Dependencies | Branch | State | PR / Commit |
|---|---|---|---|---|---|---|---|
| `SB05` | W1 | — | P0 | — | `task/sb05-open-denial` | `Merged` | PR #42 (`46c816e`) |
| `SB06` | W1 | — | P0 | — | `task/sb06-artifact-checks` | `Merged` | PR #43 (`0d87442`) |
| `SB07` | W1 | — | P2 | — | `task/sb07-can-replay` + `fixes` | `Merged` | PR #44 + #46 (`b256f5d`) |
| `SB14` | W1 | — | P2 | — | `task/sb14-diagnostic-model` | `Merged` | PR #45 (`6a60937`) |
| `SB01` | W2 | L1 | P0 | Schematic baseline (`GPIO11`) | `task/sb01-twai-isolated-tx` | `Proposed` | — |
| `SB09` | W2 | L2 | P2 | `SB07` | `task/sb09-can-sequence-decoder` | `Proposed` | — |
| `SB17` | W2 | L3 | P2 | `SB14`, PR #40/#41 | `task/sb17-elm-exchange-context` | `Proposed` | — |
| `SB02` | W3 | L1 | P0 | `SB01` | `task/sb02-passive-startup-health` | `Waiting SB01` | — |
| `SB18` | W3 | L2 | P2 | `SB07`, `SB17` | `task/sb18-per-ecu-monitor-ui` | `Waiting SB17` | — |
| `SB11` | W3 | L3 | P0 | — (Paper only) | `task/sb11-g2-protected-design-draft` | `Proposed` | — |
| `SB03` | W4 | L1 | P0 | `SB02` | `task/sb03-receive-cutoff-watchdog` | `Waiting SB02` | — |
| `SB19` | W4 | L2 | P2 | `SB18` | `task/sb19-fault-freeze-frame-attribution` | `Waiting SB18` | — |
| `SB04` | W5 | L1 | P0 | `SB03` | `task/sb04-bus-id-telemetry-validation` | `Waiting SB03` | — |
| `SB20` | W5 | L2 | P1 | `SB11`, `SB19` (Paper only) | `task/sb20-active-reader-architecture-review` | `Waiting SB11+SB19` | — |
| `SB08` | W6A | L1 | P1 | `SB04`, `SB05`, `SB07` | `task/sb08-shared-capture-workflow` | `Waiting SB04` | — |
| `SB10` | W6B | L1 | P1 | `SB08`, `SB09` | `task/sb10-load-burst-soak-validation` | `Waiting SB08+SB09` | — |
| `SB15` | W6B | L2 | P1 | `SB08`, `SB06` | `task/sb15-closed-policy-usb-lease` | `Waiting SB08` | — |
| `SB12` | W7 | L1 | P1 | `SB06`, `SB10` (Paper only) | `task/sb12-g1-decision-packet` | `Waiting SB10` | — |
| `SB13` | W7 | L2 | P2 | `SB11`, `SB12` (Paper only) | `task/sb13-g2-acceptance-spec` | `Waiting SB12` | — |
| `SB16` | **Excl.** | — | P2 | `SB09`, `SB13`, **Accepted G2** | — | **`EXCLUDED`** | Blocked on Gate `G2` |

### 13.3 Owner Review Packet Template (Per Task / Wave)

```text
=== OWNER REVIEW PACKET: <SB_ID> ===
Task & Branch     : <SB_ID> (<BRANCH_NAME>) from Base SHA <BASE_SHA> -> Head <FINAL_SHA>
Changed Files     : <EXACT FILE LIST + DIFFSTAT>
Contract Impact   : None / Explicit Question Requiring Owner Decision
Supervisor Verify : dotnet test (<PASS>/<FAIL>/<SKIP> across projects), verify-all.ps1 exit <CODE>,
                    check-no-tx + SelfTest exit <CODE>, flash-bench -SelfTest exit <CODE>,
                    ESP-IDF v5.2.7 + ELF symbol check (if FW): <RESULT>
Auditor Diff Gate : PASS / FAIL (0 private paths, 0 emails, 0 VINs, 0 unauthorized files)
Independent Review: 0 Open Blockers, 0 Open Majors (<FIX_ROUNDS> rounds used). Agent review only (not human sign-off).
Unrun Checks/Risks: <PHYSICAL G1-G5 HARDWARE CHECKS, KNOWN BENCHMARK SKIPS, OPEN ITEMS>
Requested Decision: Authorize push + PR creation (y/n)? Merge order?
```

---

## 14. Failure Recovery, Rollback & Parallel Physical Bench Prep

### 14.1 Harness Failure Recovery Procedures

1. **Corrupted or mis-scoped worktree:** Inspect and log evidence, notify Owner, never run destructive `git reset --hard` on unbacked owner edits; remove cleanly only via `git worktree remove` after confirming commit or explicit Owner instruction to discard.
2. **Missing ESP-IDF `v5.2.7` install:** Stop Lane 1 (`SB01`–`SB03`) cleanly as `Blocked`; continue Lanes 2–3 software/paper tasks (`SB09`, `SB17`, `SB18`, `SB19`, `SB11`) unimpeded. Request explicit Owner authorization before any download.
3. **Contract / Format escalation (`SB02`, `SB03`, `SB17`):** Implementer commits partial research or leaves worktree clean and stops with exact options (`Option A` preserve v1.1 / `Option B` bump version + golden vectors). Wait for Owner ADR / decision record before resuming.
4. **Fix-loop exhaustion (2 rounds):** Stop task, keep existing commits intact on its branch (do not amend/rebase), deliver full findings + diff packet to Owner.
5. **Stacked-branch ripple:** If Owner merges an upstream stacked fix before downstream PR merges, Supervisor creates a clean follow-up merge commit from `main` (preserving review history without force-push) or waits for Owner rebase authorization.

### 14.2 Owner Parallel Physical `G1` Bench Prep Checklist (Independent of Software Agents)

While Waves 2–7 execute purely offline in isolated worktrees, the Owner may physically prepare the `G1` bench (no software commands executed until `G1` checkpoint Item 16 is signed later):

1. **Adafruit CAN Pal rev A (`JP2` 7-pin header):** Solder clean 2.54 mm header pins; inspect solder joints under magnification for zero bridges between `VCC`/`GND`/`RX`/`TX`/`SLNT`.
2. **Node A double-interlock harness:** Connect `JP2.VCC -> J1.3V3`, `JP2.GND -> GND`, `JP2.RX -> GPIO4 (J1 pin 4)`, **`JP2.TX -> 3V3`**, **`JP2.SLNT -> 3V3`**, `SW2` termination = **`ON`**. Leave **`GPIO11` (`J1` pin 17)** completely bare/unconnected.
3. **Node B bench generator:** Confirm Node B exact chip (`esp32` dev board COM port) and second 3.3 V CAN transceiver (`TX -> GPIO5`, `RX -> GPIO4`, `SLNT -> GND`, `SW2 = ON`), linked twisted-pair `CANH-CANH`, `CANL-CANL`, common `GND`. **Zero +12 V anywhere on the bench.**
4. **Power-off multimeter check:** Verify `58–63 Ω` across `CANH–CANL` (both switches ON) and zero shorts among `5V0`, `3V3`, `GND`, `CANH`, `CANL`.
5. **Item 12 Independent Observer:** Stage logic analyzer or oscilloscope probes for Node A `TXD` and `CANH`/`CANL` prior to requesting `G1` physical test authorization.
