# OVL-D1 — Task Overview: Acquisition Truthfulness & Persistence Separation

- **Task ID:** `OVL-D1`
- **Finding Remediated:** `F-D1` (*Simulator replaces finalization evidence with a sample claim*, `docs/audit/06_DESKTOP_AND_USER_EXPERIENCE.md`)
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`
- **Worktree:** `<repo>\.wt\d1`
- **Base Commit:** `1fe8a88`
- **Priority:** `P1` (Desktop UI & evidence truthfulness; prerequisite for `OVL-D2`)
- **Safety Gate Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**. Offline synthetic acquisition only.

---

## 1. Repository State at Task Start

1. **Branch & Commit:** Branched cleanly to `fix/ovl-d1-acquisition-truthfulness` from `1fe8a88`.
2. **Untouched Preserved Files:** `docs/audit/05_EVIDENCE_STORAGE_AND_REPLAY.md` and `docs/audit/06_DESKTOP_AND_USER_EXPERIENCE.md` preserved verbatim.
3. **Boundary Coordination (Batch 02):**
   - `OVL-D1` owns `src/OpenVehicleLab.Desktop/Acquisition/*`, `AcquisitionMonitor.xaml`, `AcquisitionMonitor.xaml.cs` (status/persistence/navigation truthfulness only), `tests/OpenVehicleLab.Desktop.Tests/Acquisition/AcquisitionTruthfulnessTests.cs`, and `docs/implementation/OVL-D1/*`.
   - `OVL-D3` owns background task/cancellation/shutdown lifecycle in `AcquisitionMonitor.xaml.cs` and `MainWindow.xaml.cs` (left untouched here).
   - `OpenVehicleLab.Core` (`ElmObservationSource.cs`) was NOT modified; conservative session-level persistence wording is used instead of inventing per-observation durability receipts.

---

## 2. Objectives & Boundaries

### In Scope
1. Introduce explicit domain-aligned UI status contracts in `OpenVehicleLab.Desktop.Acquisition` (`AcquisitionSourceKind`, `AcquisitionPersistenceState`, `AcquisitionNavigationEligibility`, `AcquisitionStatusSnapshot`, `AcquisitionTruthfulnessTracker`).
2. Separate UI display controls in `AcquisitionMonitor.xaml` and `AcquisitionMonitor.xaml.cs` so source kind, lifecycle state (`AcqStateText`), session finalization (`AcqFinalizationText`), session-level persistence (`AcqPersistenceText`), and selected measurement quality (`AcqQualityText`) are never conflated or overwritten on channel selection.
3. Gate `OpenSessionButton`, `InspectCapturedEvidenceButton`, and `ViewCapturedFaultsButton` strictly on real on-disk SQLite database presence (`File.Exists(WorkspacePaths.GetDatabasePath(workspace, sessionId))`) plus confirmed terminal session finalization (complete or confirmed incomplete prefix), never on non-empty path strings alone.
4. Preserve all existing `x:Name` WPF elements relied on by `tests/DesktopReplaySmoke.cs`, including `"STALE:"` prefix on `AcqReading` post-stop.
5. Publish explicit status contracts for downstream Wave 2 work (`OVL-D2`).

### Explicit Exclusions
- No changes to `OpenVehicleLab.Core`, `ElmObservationSource.cs`, `MainWindow.xaml.cs`, `OpenVehicleLab.Desktop.csproj`, `OpenVehicleLab.slnx`, or `docs/audit/`.
- No refactoring of D3 background `Task`, `CancellationTokenSource`, or `Unloaded`/`Dispose` ownership.
- No physical serial port access, hardware probing, or CAN TX.
