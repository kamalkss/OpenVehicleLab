# OVL-D2 — Acceptance Report

- **Task ID:** `OVL-D2` (`F-D2` — Sensor Identity, Per-Channel Freshness & Bounded UI Coalescing)
- **Branch:** `fix/ovl-d2-sensor-freshness`
- **Base Commit:** `b2f69cc` (Wave 2A) / `6123d91` (Wave 2B merge of `afda4e4`)
- **Status:** **Software Verified (Ready for Batch 02 Integration & Owner Review)**
- **Safety Posture:** Gate `G0` intact; physical gates `G1`–`G5` remain **Unpassed**.

---

## 1. Acceptance Criteria Checklist

| Criterion | Status | Evidence |
|---|---|---|
| Per-`(Operation, ResponderEcu, AcquisitionContext)` identity with explicit `"(unknown ECU)"` normalization | **Pass** | `MeasurementChannelKey` + unit & STA multi-ECU tests |
| Per-channel monotonic `Stopwatch`-based age isolated from other channels and wall-clock jumps, with separate global stream heartbeat | **Pass** | `ChannelFreshnessTracker`, `ChannelFreshnessSnapshot`, `AcqAgeText` vs `AcqHeartbeatText` |
| Multi-ECU responses (`7E8` vs `7E9` vs `(unknown ECU)`) never merge into a single chart trace | **Pass** | `AcquisitionMonitor.AssignChannelItem`, `LiveChannelChartBuilder`, `StaWpfMultiEcuRespondersSeparateChannelRowsAndNeverMergeTraces` |
| Preserves legitimate numeric `0`; never coerces Invalid/Missing/Unsupported/Timeout/NoResponse/Malformed to `0` | **Pass** | `ChannelFreshnessSnapshot.FormatValueSummary`, `LiveChannelChartBuilder`, unit tests 4–7 |
| Clock discontinuities flagged and chart runs split cleanly without interpolation | **Pass** | `ChannelFreshnessTracker`, `LiveChannelChartBuilder`, unit test 11 |
| Empty search filter / null selection explicitly clears stale sensor detail & chart without disturbing `OVL-D1` banners | **Pass** | `AcquisitionMonitor.ApplyChannelFilter` / `UpdateSelectedChannelDisplay`, `StaWpfEmptySearchFilterClearsStaleReadingAgeQualityAndChart` |
| Restart clears prior histories, ages, errors, and dynamic ECU rows; stop preserves `"STALE:"` & `STALE (...)` | **Pass** | `ResetChannelsForNewSession`, `StaWpfRestartAcquisitionClearsPriorChannelsAgesAndDynamicEcuRows` |
| Bounded UI coalescing (`BoundedUiUpdateCoalescer`) bounds pending keys and dispatcher work without throttling SQLite | **Pass** | `BoundedUiUpdateCoalescer`, `SensorFreshnessPerformanceTests` (`1.9 B/obs`, `5` flushes vs `20,000`), SQLite integration test |
| Full `OVL-D1` and `OVL-D3` compatibility & smoke tests green | **Pass** | `OpenVehicleLab.Desktop.Tests` (`56/56`), `DesktopReplaySmoke.cs` (`exit 0`), `CoreDependencyGuardTests` (`7/7`), Release build (`0` warnings/errors) |

---

## 2. Explicit Non-Claims & Remaining Limitations

1. **Offline Synthetic Scope Only:** All verification used scripted synthetic `IElmTextTransport` streams and temporary SQLite workspaces under Gate `G0`. No physical hardware or serial ports were accessed.
2. **Wave 2A/2B Cross-Agent & Owner Review:** Independent cross-agent review and owner acceptance remain required before merging into `main`.
