# Batch 03 — Proposed Strategic Continuation Roadmap

**Status:** Proposal only (unexecuted; requires owner selection and explicit task authorization). All physical hardware work remains gated under [docs/SAFETY.md](../../SAFETY.md) (`G1`–`G5` unpassed).

---

## Recommended Next Eligible Software Batch (`Batch 03A` — Offline Core, Parity & Tooling Polish)

Before crossing any physical gate (`G1`–`G5`), a compact, high-leverage **Batch 03A** completes the remaining offline `Gate G0` audit backlog (`F-S4`, `F-DG1`–`F-DG3`, `F-SEC1`, `F-T1`, `F-R1`, `F-R2`, `F-C1`, `F-FW2`):

1. **`OVL-S4` (`F-S4` — Medium):** Extend `SqliteSessionIntegrityValidator` with covering-index aggregate validation of `kind=1` (`SyntheticSample` availability/validity/value truth-table) and `kind=2` (`RawBytes` `raw_bytes` bounds) so `InspectAsync` and `OpenTerminalSnapshotAsync` match `ReadRecordsAsync` row validation 100% within existing benchmark latency bounds.
2. **`OVL-DG-FIX` (`F-DG1`, `F-DG2`, `F-DG3`, `F-SEC1`, `F-C1`):**
   - Stop timed CSV imports (`CsvImportObservationSource`) from fabricating `+1` ticks on blank/unparseable timestamp cells (`F-DG1`).
   - Bound `CsvPreviewResult.DetectDelimiter` line length before allocating (`F-SEC1`).
   - Key `DiagnosticSensorCatalogBuilder` imported measurement merges by `(SignalId, Channel, Unit)` (`F-DG2`), align `%` vs `pct` unit handling (`F-C1`), and harden forward-slash path & punctuation-wrapped VIN redaction (`F-DG3`).
3. **`OVL-T1` (`F-T1`):** Add a single deterministic PowerShell/script build+test entrypoint (`tools/verify-all.ps1`) that optionally builds or locates `firmware/protocol`, sets `OVL_NATIVE_PRODUCER_PATH`, runs all 5 test projects + `DesktopReplaySmoke.cs`, and normalizes the shared Desktop STA dispatcher fixture.

---

## Strategic Multi-Phase Horizons (Section 26 Architecture Plan)

### A. Physical Acquisition Readiness (`OVL-006H-B` Closure -> `G1` / `G3`)
- Complete formal `OVL-006H-B` physical USB + UART0 (`COM6`) stack/heap telemetry record (`F-FW1`), verify intentional USB disconnect recovery (`UnknownTail`), and prepare Gate `G1` electrical isolation evidence and Gate `G3` read-only commercial ELM/STN bench adapter qualification (`OVL-011`).

### B. Real-Time Multi-ECU Acquisition Architecture
- Promote `ElmObservationSource` from fixed polling cycles to priority-scheduled, bounded-queue acquisition (`fast critical channels` vs `slow background PIDs/DTCs`), capturing post-reply monotonic host/adapter timing (`F-R1`) alongside explicit multi-ECU responder channels cleanly matching Batch 02 `MeasurementChannelKey`.

### C. Signal-Processing Architecture (Offline Pure Core Engines)
- Add pure, deterministic time-series processors in `OpenVehicleLab.Core` operating strictly on `ClockSegment`-isolated valid runs (zero cross-boot tick subtraction, zero unflagged interpolation across gaps):
  - Rolling window statistics (`min/max/mean/stddev/IQR`), rate-of-change (`dx/dt`), threshold/dwell event detection, irregular-sampling-aware resampling, and frequency/harmonic summaries (`OVL-015`).

### D. Evidence-Backed Diagnostic Intelligence
- Upgrade `OfflineDiagnosticInvestigator` and `GuidedInvestigationEvaluator` with structured competing-hypothesis weighting: explicit supporting evidence, contradicting evidence (e.g., normal fuel trims refuting lean fault hypotheses), applicability confidence gating (`Unknown` vs `UserSupplied` vs verified calibration), and longitudinal pre/post-repair deltas across `VehicleHistoryEntry` baselines.

### E. Future Isolated Read-Only AI & ML Integration (`OVL-016`)
- Enforce strict separation: external MCP / LLM / ONNX analysis runs in an isolated read-only process (`OVL-016`) consuming only immutable committed SQLite terminal snapshots + versioned `OVL-CANON-1` / `OVL-INTERP-1` digests.
- Record model identity, feature-extraction version, calibration applicability, confidence intervals, and explicit `"Insufficient Evidence"` states so AI outputs remain inspectable hypotheses that **never** trigger hardware commands, clear DTCs, or bypass `Core` safety invariants.
