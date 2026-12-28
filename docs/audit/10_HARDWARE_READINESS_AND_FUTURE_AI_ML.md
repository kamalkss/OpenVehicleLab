# 10 · Hardware Readiness, Publication, and Future AI/ML

Baseline: `ea73ebda2619c42f1eabd5a881637a70e71206fd` (`OVL-S1` merged). Compare [SAFETY.md](../SAFETY.md), [PUBLICATION.md](../PUBLICATION.md), [ROADMAP.md](../ROADMAP.md), [OVL-006H-B.md](../tasks/OVL-006H-B.md), [FUTURE_GATES.md](../tasks/FUTURE_GATES.md), and [PRACTICAL_ACQUISITION_AND_HARDWARE_PREFLIGHT.md](../research/PRACTICAL_ACQUISITION_AND_HARDWARE_PREFLIGHT.md).

## Safety gate posture (`G0`–`G5`)

| Gate | Status at `ea73ebd` | Verified evidence | Blocking gaps |
|---|---|---|---|
| **G0** Offline Software | **Accepted (2026-12-08)** | Synthetic-only CLI/Core/Storage/Replay/Desktop; `Core` zero external deps; `OVL-CANON-1` & `OVL-INTERP-1` cross-verified with Python oracles; `OVL-S1` closed `F-S1` | None for `G0` offline scope; see `09` for unrun native C++ / Desktop smoke in this worktree |
| **G1** Bench Passive / USB | **Unpassed (Blocked)** | Host USB workflow (`AcquireCommand`, `UsbSyntheticAcquisitionWorkflow`, `PersistedAcquisitionVerifier`), `OVL-WIRE-1` + `OVL-SYNTHETIC-CONTROL-1` + ESP-IDF `v5.4.5` CI build (`48823844932`), read-only Windows PnP (`COM5` `VID_303A&PID_1001&MI_00`, `COM6` CH343) | Exact ESP32-S3 PCB/module/flash/PSRAM identity (`N16R16` vs `N16R8` vs `N8`), pre-flash backup, owner checkpoint sign-off (`OVL-006H-B.md:44-60`), CAN transceiver schematic/termination |
| **G2** Vehicle Passive | **Unpassed** | None | Wiring review, high-impedance / isolated transceiver, hardware TX-inhibit across boot/reset/power loss, independent listen-only verification |
| **G3** Read-Only OBD | **Unpassed** | Software-only `ElmOperationPolicy` allowlist, `ElmAcquisitionSession`, `ElmResponseParser`, `ScriptedElmTransport` tests | Genuine STN2255/OBDLink EX model & driver sign-off, bench OBD simulator oracle check, physical COM disconnect/fault tests |
| **G4** Enhanced Diagnostics | **Unpassed** | Offline `UdsEnhancedDecoder` (`0x19`/`0x22`) + `VehicleDefinitionLoader`/`Evaluator` capping unverified packs below `VerifiedApplicable` | Exact UK 2011 Lexus IS250 (`4GR-FSE`) EWD/calibration verification (`OVL-009`), real captures outside Git, reference cross-check |
| **G5** Oscilloscope | **Unpassed** | None | `WaveformBlock` representation not yet implemented; protected automotive scope/probe review |

## Packaging, distribution, and open-source readiness

* **Current state:** Source-only `.NET 10` repository (`OpenVehicleLab.slnx`, `net10.0` + `net10.0-windows`) with NuGet lockfiles (`packages.lock.json`) and zero telemetry/auto-updaters.
* **Gaps before `OVL-017` public release (`docs/PUBLICATION.md`):**
  1. No `LICENSE` selected/committed (MIT vs Apache-2.0 candidates).
  2. No `THIRD-PARTY-NOTICES` inventory for NuGet dependencies (`Microsoft.Data.Sqlite 10.0.15`, `System.IO.Ports 10.0.15`, `SQLitePCLRaw.*`).
  3. No Desktop publish/installer manifest (`SingleFile`/framework-dependent packaging, SmartScreen/signing posture, crash-dump/AppData documentation).
  4. Full reachable Git history, branch, tag, and PR log privacy audit (`PUBLICATION.md:5`) has not been performed.
  5. Documentation sync needed on `ARCHITECTURE.md:5` / `ROADMAP.md:3-4` (`F-P1`).

## Future signal processing, ML, and AI / MCP readiness

* **Strong architectural foundation in `Core`:**
  * Evidence-first immutable raw storage (`OwnedBytes`, `ObdRawEnvelopeV1`, `EnhancedDiagnosticRawEnvelopeV1`) keeps raw payloads strictly separated from derived interpretations (`OVL-INTERP-1`, `DiagnosticInvestigationReport`), allowing future DSP/anomaly/ML models to run purely as versioned offline projections over `ICommittedEvidenceReader` without altering `EvidenceDigest`.
  * Explicit `FixedPointValue`, `SampleValidity` (`Valid(0)` != `Missing`), `CapabilityAvailability`, `ClockSegment` boundaries, and `lossGapAppendIndices` prevent future ML pipelines from training on sentinel zeros, mixing unaligned clock segments, or ignoring capture gaps.
  * `DiagnosticInvestigationReport` and `GuidedInvestigationEvaluation` already separate supporting observations, contradicting observations, missing checks, and alternative hypotheses without collapsing uncertainty into opaque confidence scores.
* **Gaps to address before `OVL-015` (oscilloscope) & `OVL-016` (isolated MCP / AI):**
  1. **Waveform block representation (`OVL-015`):** `EvidenceRepresentation.WaveformBlock` (`C/Evidence/EvidenceRepresentation.cs`) exists in the contract enum, but `SqliteSchema` (`records` table), `OVL-CANON-1`, and `RecordingOptions` (`64 KiB` max individual payload) are sized for discrete scalar/envelope records; high-rate scope blocks (e.g. `1 MS/s` channels) will need chunked/segmented binary storage or `OVL-CANON-2` streaming blocks after benchmark validation (`ADR 0002` D2).
  2. **Deterministic time-weighted signal processing:** `SignalSummaryStatistics` (`C/Diagnostics/SignalSummaryStatistics.cs`) computes unweighted sample mean/median/std-dev and rightly warns on irregular sampling; future integral/derivative/FFT features must compute `ClockArithmetic` time-weighted windows strictly inside single `ClockSegment`s and break on `lossGapAppendIndices`.
  3. **Isolated read-only MCP boundary (`OVL-016`):** No `OpenVehicleLab.Mcp` assembly exists yet (good — avoids premature surface). When introduced, it must run in a separate least-privilege process reading only finalized/exported read-only SQLite snapshots (`SqliteSnapshotExporter` / `ICommittedEvidenceReader`), enforce strict output/query bounds, never receive `ISessionWriter` or `System.IO.Ports` / `ElmOperationPolicy` references, and treat imported diagnostic text/DTC strings as untrusted prompt-injection data.
