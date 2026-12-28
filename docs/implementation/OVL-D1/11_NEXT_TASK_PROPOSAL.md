# OVL-D1 — Next Task Proposal

- **Completed Task:** `OVL-D1` (`F-D1` — Acquisition Truthfulness & Persistence Separation)
- **Branch:** `fix/ovl-d1-acquisition-truthfulness`

---

## Proposed Next Tasks (Per Batch 02 Dependency Graph)

1. **`OVL-D3` UI Wiring (Agent 4 — Wave 2):** Wire the `OVL-D3` lifecycle/shutdown controller cleanly into `AcquisitionMonitor.xaml.cs` and `MainWindow.xaml.cs`, preserving the `OVL-D1` `AcquisitionTruthfulnessTracker` / `AcquisitionStatusSnapshot` contract and dedicated XAML status banners (`AcqFinalizationText`, `AcqPersistenceText`).
2. **`OVL-D2` (Agent 6 — Wave 2, depends on `OVL-D1` + `OVL-D3`):** Remediate `F-D2` (per-channel / per-ECU observation freshness, empty-filter clearing, and multi-ECU trace separation) on top of `AcquisitionMonitor.CurrentStatus` and `UpdateSelectedChannelDisplay()` without altering `AcqFinalizationText`, `AcqPersistenceText`, or navigation eligibility rules.
