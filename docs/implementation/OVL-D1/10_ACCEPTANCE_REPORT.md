# OVL-D1 — Acceptance Report

- **Task ID:** `OVL-D1` (`F-D1` — Acquisition Truthfulness & Persistence Separation)
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`
- **Base Commit:** `1fe8a88`
- **Status:** **Software Verified (Ready for Batch 02 Wave 1 Integration & Owner Review)**
- **Safety Posture:** Gate `G0` intact; physical gates `G1`–`G5` remain **Unpassed**.

---

## 1. Acceptance Criteria Checklist

| Criterion | Status | Evidence |
|---|---|---|
| Separate source kind, lifecycle, finalization, persistence, and selected measurement quality | **Pass** | `AcquisitionSourceKind`, `AcquisitionPersistenceState`, `AcquisitionStatusSnapshot`, `AcqStateText`, `AcqFinalizationText`, `AcqPersistenceText`, `AcqQualityText` |
| Never claim per-observation durability receipts | **Pass** | `AcqPersistenceText` states session-level confirmation (`no per-observation receipt`) and `AcqQualityText` states `live preview; no per-observation DB receipt` |
| Channel selection preserves terminal failure/finalization status | **Pass** | `StaWpfFailedStartupWithoutDbDisablesNavigationAndPreservesFailureAcrossChannelSelection` |
| Navigation enabled ONLY when SQLite DB file exists on disk AND terminal capture confirmed (complete or confirmed incomplete prefix) | **Pass** | `AcquisitionTruthfulnessTracker.EvaluateNavigationLocked` + unit & STA tests |
| All 11 required scenarios tested (unit + STA WPF) | **Pass** | `OpenVehicleLab.Desktop.Tests`: `12 passed, 0 failed, 0 skipped` |
| Smoke test & build green | **Pass** | Solution Release build `0 Warning(s), 0 Error(s)`; `DesktopReplaySmoke.cs` exited `0` |

---

## 2. Explicit Non-Claims & Remaining Limitations

1. **Session-level confirmation only:** As constrained by `OVL-D1`, `Core`/`ElmObservationSource` was not altered to add per-observation SQLite commit receipts; the UI honestly reports session-level SQLite confirmation and flags `LivePreviewObservationCount > CommittedObservationCount` discrepancies.
2. **Wave 2 Dependencies:** Per-channel freshness/ECU separation (`F-D2` / `OVL-D2`) and window/tab shutdown lifecycle ownership (`F-D3` / `OVL-D3`) remain owned by their respective Batch 02 agents.
3. **Human Owner & Cross-Agent Review:** Cross-agent adversarial review and owner acceptance remain required before merging into `main`.
