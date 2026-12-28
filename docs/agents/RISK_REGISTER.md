# Risk Register — All Controls Unverified Until Implemented and Tested

**Important:** A documented architectural mitigation is **not** a verified control. Every row below remains **Open / Unverified** until its verification gate produces actual evidence.

| Risk | Consequence | Proposed Architectural Mitigation | Target Gate / Slice | Control Status |
|---|---|---|---|---|
| Specification gravity | Unfinished theoretical platform | Freeze excess planning; deliver small vertical slices (`OVL-002`–`005`) | Owner / `OVL-002` | Open (Unverified) |
| Documentation drift | Conflicting contracts and agent mistakes | One normative home per requirement; supersede rather than duplicate | `OVL-001` | Mitigated in review |
| Wrong evidence origin | Misattributed synthetic/imported/physical data | Independent `Origin`, `AcquisitionMethod`, `ExecutionMode`, `Representation` | `OVL-003` / `005` | Open (Unverified) |
| Invalid values appearing as zero | False diagnostics and distorted charts | Typed `SampleValidity` vs `CapabilityAvailability`; no numeric absence sentinels | `OVL-003` / `005` | Open (Unverified) |
| Clock reset / mismatch ambiguity | Reordered events or false correlation | Explicit `ClockSegment`s, `AppendIndex` order, forbid unaligned subtraction | `OVL-003` / `015` | Open (Unverified) |
| Silent recorder loss | False confidence in incomplete capture | Bounded ingress + explicit stage-local `QualityEvent` loss accounting | `OVL-004` | Open (Unverified) |
| Unbounded memory | OOM under bursts or large payloads | Enforce both item count and payload byte limits + max record size before copy | `OVL-004` | Open (Unverified) |
| Writer failure deadlock | Hung producer waiting on full channel | Prompt writer fault propagation cancelling/completing ingress | `OVL-004` | Open (Unverified) |
| Ambiguous transaction result | Lost or miscounted committed prefix | Transactional batch + `commit_cursor` update; recovery consults persisted state | `OVL-004` | Open (Unverified) |
| Database corruption / active-writer clash | Destroyed session or false crash status | Per-session DB, WAL/FULL verification, exclusive lock check before recovery | `OVL-004` | Open (Unverified) |
| Misleading completeness | Normal stop with gaps reported complete, or stale completeness accepted by read-only inspection (`F-S1`) | Separate runtime state, operational outcome, and `Completeness` + reasons; enforce shared `SessionIntegrityRules` and `SqliteSessionIntegrityValidator` across writer finalization, `InspectAsync`, `RecoverAsync` preflight, and `OpenTerminalSnapshot` | `OVL-004` / `OVL-S1` | Integrated on `main` (PR #34); `V1` FR-6 ordering fix **Software verified**; merged to `main` (PR #35); no separate owner acceptance recorded |
| Local JSON sidecar concurrent data loss & unbounded reads (`F-S3`) | Lost history/notes/investigations or UI crashes on malformed/oversized/locked JSON (`F-D5`) | Cross-process `.lock` file + bounded stream read + unique `.tmp` atomic replace (`AtomicLockedJsonFile`) + recoverable `DesktopContextStorageCoordinator` preserving damaged files & form edits | `OVL-S3` / `OVL-D5` | **Software verified**; merged to `main` (PR #35); no separate owner acceptance recorded |
| Desktop preview vs persistence / stale age / lifecycle / session identity drift (`F-D1`–`F-D4`, `F-A1`) | Operator confuses unconfirmed live preview, unrelated PID age, interrupted shutdown, or wrong workspace session for confirmed evidence | Multi-dimensional `AcquisitionTruthfulnessTracker`, per-`(Operation, ECU)` `ChannelFreshnessTracker` + `BoundedUiUpdateCoalescer`, window-owned `AcquisitionLifecycleController` bounded async shutdown, workspace-qualified `SessionReference` + `SessionSwitchCoordinator` | `OVL-D1`–`OVL-D4` | **Software verified**; merged to `main` (PR #35); no separate owner acceptance recorded |
| Cross-platform digest drift | Non-reproducible replay across OS/locales | `OVL-CANON-1` length-prefixed encoding, integer ticks, versioned PRNG, CI matrix | `OVL-003` / `005` | Open (Unverified) |
| Incorrect decoder | Corrupted historical analysis | Immutable raw evidence; pure versioned decoders; separate evidence/interp digests | `OVL-005` / `014` | Open (Unverified) |
| Unsupported import claims | Fake raw bus provenance or unsafe archive | Explicit `FileImport` / `ReportedSample` provenance, strict size/path bounds | Track B (v0.2) | Open (Unverified) |
| Real vehicle data / VIN leakage | Privacy exposure in public Git history | Local workspace outside Git, synthetic fixtures only, full history/PR/log audit | `OVL-017` | Open (Unverified) |
| Unsafe hardware / electrical transient | Vehicle or bus damage | Independent physical gates (`G1`–`G5`), hardware TX inhibit, no raw `Send` | `G1` / `G2` / `G3` | Open (Unverified) |
| Unauthorized AI commands | Unsafe actuation or prompt injection | Separate least-privilege read-only MCP process over approved snapshots only | `OVL-016` | Open (Unverified) |
| Custom hardware delay | Entire software product blocked on PCB/gates | Parallel Track A (Software), Track B (Practical data), Track C (ESP32) | Roadmap | Open (Unverified) |
| Dependency sprawl / supply chain | Bloated attack surface and breakages | Minimal standard-library-first deps, exact pins, lockfiles, least-privilege CI | `OVL-002` / `017` | Open (Unverified) |
| Public claims exceeding evidence | Misleading safety or capability promises | Explicit non-claims in README; support status and limitations per feature | `OVL-017` | Open (Unverified) |
