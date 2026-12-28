# OVL-D1 — Performance & Allocation Notes

- **Task ID:** `OVL-D1`
- **Scope:** UI-thread overhead of `AcquisitionTruthfulnessTracker` and `AcquisitionMonitor` status rendering

---

## 1. Design Characteristics

- **No Synchronous SQLite Queries on UI Thread:** `AcquisitionTruthfulnessTracker` computes `AcquisitionStatusSnapshot` purely in memory from the already-returned `RecordingResult` and a single `File.Exists` check at terminal completion (`CompleteRecording`) and explicit `Refresh()` calls. It never opens SQLite on the WPF dispatcher thread during live polling (`RecordLivePreview()` does zero filesystem I/O).
- **Frozen Brushes:** `DefaultInfoBrush`, `ConfirmedBrush`, `WarningBrush`, and `FaultBrush` are allocated once as frozen `SolidColorBrush` instances in `AcquisitionMonitor` rather than allocating brushes on each live observation tick.
- **Bounded Snapshot Allocation:** Each `RecordLivePreview()` allocates one small immutable `AcquisitionStatusSnapshot` and `AcquisitionNavigationEligibility` record.

---

## 2. Unmeasured Metrics

No dedicated microbenchmark harness was run for `OVL-D1` (no performance benchmark was part of `OVL-D1` acceptance criteria). Observed wall-clock test times are recorded in `05_TEST_AND_VERIFICATION_REPORT.md` only as actual test suite timings.
