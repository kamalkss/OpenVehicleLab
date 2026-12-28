# OVL-D2 — Next Task Proposal

- **Completed Task:** `OVL-D2` (`F-D2` — Sensor Identity, Freshness & Coalescing, Wave 2A + Wave 2B)
- **Branch:** `fix/ovl-d2-sensor-freshness`

---

## Proposed Next Tasks (Per Batch 02 Dependency Graph)

1. **`OVL-D4` / `OVL-D5` (`MainWindow` Session Identity & Local Annotation Error Boundaries):** Now that `OVL-D1`, `OVL-D2`, and `OVL-D3` are complete on `AcquisitionMonitor`, proceed with `MainWindow.xaml.cs` session/workspace disambiguation (`F-D4`) and local note/history failure containment (`F-D5`).
2. **Cross-Agent Integration & Regression Verification:** Merge `fix/ovl-d2-sensor-freshness` into the Batch 02 integration branch after independent review, and execute the full offline solution test suite + `DesktopReplaySmoke.cs` end-to-end.
