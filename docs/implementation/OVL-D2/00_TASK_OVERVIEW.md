# OVL-D2 — Task Overview: Sensor Identity, Per-Channel Freshness & Bounded UI Coalescing (Wave 2A Foundation)

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Finding Remediated:** `F-D2` (*Another observation refreshes the selected age*, `docs/audit/06_DESKTOP_AND_USER_EXPERIENCE.md`)
- **Branch:** `fix/ovl-d2-sensor-freshness`
- **Worktree:** `<repo>\.wt\d2`
- **Base Commit:** `b2f69cc` (includes `OVL-D1` status/truthfulness contracts and `OVL-D3` lifecycle controller foundation)
- **Priority:** `P1` (Desktop sensor identity, per-channel freshness isolation, and burst UI coalescing)
- **Safety Gate Posture:** Gate `G0` (Offline Software) intact; physical gates `G1`–`G5` remain **Unpassed**. Offline synthetic fixtures and scripted transports only.

---

## 1. Wave 2A Scope & Ownership Boundaries

Wave 2A builds the UI-independent, testable foundation under `src/OpenVehicleLab.Desktop/Acquisition/` without touching `AcquisitionMonitor.xaml`, `AcquisitionMonitor.xaml.cs`, or `MainWindow.xaml.cs` (which are wired in Wave 2B after `OVL-D3` UI integration).

### Owned Files in Wave 2A
1. **Production Components (`src/OpenVehicleLab.Desktop/Acquisition/`, strictly one primary type per file):**
   - `MeasurementChannelKey.cs`
   - `ChannelFreshnessSnapshot.cs`
   - `ChannelFreshnessTracker.cs`
   - `LiveChannelChartBuilder.cs`
   - `BoundedUiUpdateCoalescer.cs`
2. **Tests (`tests/OpenVehicleLab.Desktop.Tests/Acquisition/`):**
   - `SensorFreshnessAndIdentityTests.cs`
   - `SensorFreshnessPerformanceTests.cs`
3. **Documentation (`docs/implementation/OVL-D2/`):**
   - `00_TASK_OVERVIEW.md` through `09_ENGINEERING_LEARNING_GUIDE.md`

### Explicit Exclusions in Wave 2A
- No edits to `AcquisitionMonitor.xaml`, `AcquisitionMonitor.xaml.cs`, `MainWindow.xaml.cs`, `AcquisitionTruthfulnessTracker.cs`, `OpenVehicleLab.Core/`, `.csproj`, `.slnx`, or `docs/audit/`.
- No physical serial port access, hardware probing, flashing, or CAN TX.
