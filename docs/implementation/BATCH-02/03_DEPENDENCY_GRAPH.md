# Batch 02 — Dependency Graph and Execution Waves

```mermaid
flowchart TD
    BASE["Baseline ea73ebd (main PR #34)"] --> HARNESS["Wave 0: Desktop Harness Scaffold (1fe8a88)"]
    BASE --> S1["Wave 1 Agent 1: OVL-S1 Verification (b76b4f4)"]
    BASE --> S3["Wave 1 Agent 2: OVL-S3 AtomicLockedJsonFile (3681408)"]
    BASE --> AUDIT["Wave 1 Agent 5: Repo Audit Baseline (9444f6c)"]
    HARNESS --> D1["Wave 1 Agent 3: OVL-D1 Truthfulness + UI (ecdd3a8)"]
    HARNESS --> D3F["Wave 1 Agent 4: OVL-D3 Lifecycle Engine (51e2ee8)"]

    S1 --> V1FIX["Finding V1 FR-6 Fix (fe89897)"]
    V1FIX --> W1INT["Wave 1 Integration (b2f69cc)"]
    S3 --> W1INT
    D1 --> W1INT
    D3F --> W1INT
    AUDIT --> W1INT

    W1INT --> D3UI["Wave 2A Agent 4: D3 AcquisitionMonitor + MainWindow Closing (8911151 -> afda4e4)"]
    W1INT --> D2F["Wave 2A Agent 6: D2 Freshness + Coalescer Foundation (2b5234c)"]
    W1INT --> D4F["Wave 2A Agent 7: D4 + F-A1 Session Foundation (c3949ab)"]

    D3UI --> D2UI["Wave 2B Agent 6: D2 AcquisitionMonitor Wiring (5743492)"]
    D2F --> D2UI
    D3UI --> D4UI["Wave 2B Agent 7: D4 MainWindow Wiring (4c00109)"]
    D4F --> D4UI

    D2UI --> W2B["Wave 2B Integration (bc0bad6)"]
    D4UI --> W2B
    W2B --> D5["Wave 2C Agent 7: D5 Recoverable Context Storage (1a3aa32)"]
    S3 -.->|"Error Contracts"| D5

    D5 --> W2C["Wave 2C Integration (80038c4)"]
    W2C --> REVIEW["Wave 4: Cross-Agent Adversarial Review (Agents 5 & 1)"]
    REVIEW --> W4FIX["Wave 4 Fixes F-W4-1..F-W4-8 (9ddb354)"]
    W4FIX --> VERIFY["Final 440/440 Tests + Smoke + Benchmarks + Docs"]
```

## Integration Order Rationale

1. **`OVL-S1` + `V1` first:** Anchors deterministic `TestProcessRunnerTests` and SQLite storage/replay FR-6 parity before higher layers depend on test runs.
2. **`OVL-S3` second:** Establishes `LocalContextStorageException` and `LocalContextStorageErrorKind` in `OpenVehicleLab.Core.Diagnostics` ahead of `OVL-D5` error recovery.
3. **`OVL-D1` before `OVL-D3` UI wiring:** `D1` stabilized `AcquisitionMonitor.xaml*` truthfulness banners first while `D3` built its controller in isolation (`src/OpenVehicleLab.Desktop/Lifecycle/`), allowing `D3` Wave 2A to merge `AcquisitionMonitor.xaml.cs` cleanly onto `D1` with zero conflicts.
4. **`OVL-D3` UI wiring before `OVL-D2` & `OVL-D4` UI wiring:** Once `D3` established window-owned lifecycle in `AcquisitionMonitor.xaml.cs` and `MainWindow.xaml.cs`, `D2` touched only `AcquisitionMonitor.xaml*` + `Acquisition/` while `D4` touched only `MainWindow.xaml*` + `Sessions/` concurrently with zero file overlap.
5. **`OVL-D5` after `OVL-S3` + `OVL-D4`:** Wrapped all finalized `_noteStore`, `_historyStore`, and `_guidedStore` callers in `MainWindow.xaml.cs` cleanly without merging against `D4`.
6. **Cross-agent review & `F-W4-1`–`F-W4-8` remediation last before verification:** Caught three genuine High cross-component race bugs at the `D1`/`D2`/`D3`/`D4` integration boundaries.
