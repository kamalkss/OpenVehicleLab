# OVL-D3 — Next Task Proposal

- **Completed Task:** `OVL-D3` (`F-D3` — Wave 1 Lifecycle Foundation + Wave 2A UI & Window Shutdown Wiring)
- **Branch:** `fix/ovl-d3-application-lifecycle`

---

## Proposed Next Tasks

1. **`OVL-D2` (Wave 2B — Acquisition Channel Freshness & Multi-ECU Separation):**
   - Build on the now-integrated `OVL-D1` (`AcquisitionTruthfulnessTracker`) and `OVL-D3` (`AcquisitionLifecycleController` + `AcquisitionMonitor` + `MainWindow` shutdown barrier) foundation to remediate `F-D2` (per-channel / per-ECU staleness and freshness tracking, multi-ECU trace separation, and empty-filter UI clearing).
2. **Optional UX Follow-Up (Post-Wave-2 Owner Decision):**
   - Decide whether to relax `MainWindow.MainTabs_SelectionChanged` so users can freely inspect `Replay`/`Faults`/`Notes` tabs while `SimulatorMonitor` continues recording in the background (already supported cleanly by `AcquisitionMonitor`'s `DetachUi()`/`AttachUi()` lifecycle).
3. **Independent Review & Batch 02 Integration:**
   - Perform independent cross-agent review of `fix/ovl-d3-application-lifecycle` before merging to `main` under explicit owner authorization.
