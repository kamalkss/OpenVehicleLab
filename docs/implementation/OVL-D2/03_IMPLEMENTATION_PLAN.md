# OVL-D2 — Implementation Plan (Wave 2A Foundation)

- **Task ID:** `OVL-D2` (Wave 2A)
- **Branch:** `fix/ovl-d2-sensor-freshness`
- **Worktree:** `<repo>\.wt\d2`

---

## Execution Steps

1. **Baseline Verification & Contract Inspection**
   - Confirm isolated worktree at `b2f69cc` (`OVL-D1` + `OVL-S1` merged).
   - Inspect `AcquisitionMonitor.xaml.cs`, `AcquisitionTruthfulnessTracker.cs`, `SignalChartProjection.cs`, `SignalChartRenderer.cs`, `ElmObservationSource.cs`, `ElmAcquisitionObservation.cs`, and `OVL-D1` docs.
   - Run `dotnet restore OpenVehicleLab.slnx --locked-mode`.
2. **Implement Wave 2A Foundation Types (`src/OpenVehicleLab.Desktop/Acquisition/`)**
   - `MeasurementChannelKey.cs`
   - `ChannelFreshnessSnapshot.cs`
   - `ChannelFreshnessTracker.cs`
   - `LiveChannelChartBuilder.cs`
   - `BoundedUiUpdateCoalescer.cs`
3. **Author Comprehensive Tests (`tests/OpenVehicleLab.Desktop.Tests/Acquisition/`)**
   - `SensorFreshnessAndIdentityTests.cs` covering all 15 deterministic scenarios (zero sleeps).
   - `SensorFreshnessPerformanceTests.cs` measuring coalesced vs uncoalesced throughput, flush counts, pending key bounds, and `GC.GetAllocatedBytesForCurrentThread()`.
4. **Verify & Document**
   - Build solution in `Release` (`0 Warning(s), 0 Error(s)`).
   - Run `OpenVehicleLab.Desktop.Tests`, `SensorFreshnessPerformanceTests`, and `CoreDependencyGuardTests`.
   - Author `docs/implementation/OVL-D2/00`–`09` with exact observed outputs and commit cleanly.
5. **Wave 2B Handoff (Deferred)**
   - Wire `ChannelFreshnessTracker`, `LiveChannelChartBuilder`, and `BoundedUiUpdateCoalescer` into `AcquisitionMonitor.xaml` / `AcquisitionMonitor.xaml.cs` in Wave 2B after `OVL-D3` UI wiring merges.
