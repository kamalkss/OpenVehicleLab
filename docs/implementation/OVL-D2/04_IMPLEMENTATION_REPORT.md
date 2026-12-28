# OVL-D2 — Implementation Report (Wave 2A Foundation + Wave 2B UI Integration)

- **Task ID:** `OVL-D2`
- **Finding Remediated:** `F-D2` (*Another observation refreshes the selected age*, `docs/audit/06_DESKTOP_AND_USER_EXPERIENCE.md`)
- **Branch:** `fix/ovl-d2-sensor-freshness`
- **Worktree:** `<repo>\.wt\d2`
- **Base Commit (Wave 2A):** `b2f69cc` · **Merged Wave 1 Integration:** `6123d91` (includes `afda4e4` D1 + D3 UI/lifecycle wiring)

---

## 1. Files Created & Modified

### Wave 2A Foundation (`src/OpenVehicleLab.Desktop/Acquisition/`)
- [MeasurementChannelKey.cs](../../../src/OpenVehicleLab.Desktop/Acquisition/MeasurementChannelKey.cs) — Session-scoped canonical channel identity (`AcquisitionContext`, `Service`, `ParameterId`, `OperationId`, `SignalId`, `ResponderEcu`) normalizing null/whitespace responders to `"(unknown ECU)"` (`UnknownResponder`).
- [ChannelFreshnessSnapshot.cs](../../../src/OpenVehicleLab.Desktop/Acquisition/ChannelFreshnessSnapshot.cs) — Immutable per-channel freshness, clock-segment, validity/outcome, and optional separate `GlobalStreamHeartbeatAge` snapshot with truthful `FormatValueSummary` (preserving valid `0`, never coercing invalid/missing/unsupported to `0`) and `FormatAgeSummary` (preserving `STALE` formatting).
- [ChannelFreshnessTracker.cs](../../../src/OpenVehicleLab.Desktop/Acquisition/ChannelFreshnessTracker.cs) — Thread-safe tracker enforcing per-channel monotonic `Stopwatch`-based age isolation, bounded 120-point circular buffers (`RollingChartPointCap`), backward device-tick discontinuity detection, `ResetForNewSession(string)`, `MarkAcquisitionStopped()`, and explicit `ApplyVisibleFilter` / `SetSelectedChannel(null)` clearing.
- [LiveChannelChartBuilder.cs](../../../src/OpenVehicleLab.Desktop/Acquisition/LiveChannelChartBuilder.cs) — Single-channel `SignalChartProjection` builder splitting `SignalChartSegmentRun`s across invalid/missing/unsupported observations and clock discontinuities with non-overlapping monotonic X coordinates and explicit `GapMarkers` / `InvalidMarkers`.
- [BoundedUiUpdateCoalescer.cs](../../../src/OpenVehicleLab.Desktop/Acquisition/BoundedUiUpdateCoalescer.cs) — Bounded coalescing scheduler keeping the latest sample per `MeasurementChannelKey`, enforcing `MaxPendingKeysCap`, limiting dispatcher callback scheduling to at most one active pending flush, reusing its dispatch buffer, and tracking `ObservationsIngested`, `UiFlushesExecuted`, `CoalescedCount`, `MaxPendingKeys`, `OverflowEvictedCount`, and `ScheduledCallbackCount`.

### Wave 2B Desktop UI Integration (`src/OpenVehicleLab.Desktop/`)
- [ElmMonitorChannelItem.cs](../../../src/OpenVehicleLab.Desktop/ElmMonitorChannelItem.cs) — Added internal `ChannelKey` (`MeasurementChannelKey?`) and `IsDynamicResponderEntry` (`bool`) while preserving all existing public properties and XAML bindings.
- [AcquisitionMonitor.xaml](../../../src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml) — Preserved all existing `x:Name` controls, added explicit `AcqHeartbeatText` (`Stream heartbeat: -`) separate from per-channel `AcqAgeText`, and added `SourceEcu` binding in the channel list template.
- [AcquisitionMonitor.xaml.cs](../../../src/OpenVehicleLab.Desktop/AcquisitionMonitor.xaml.cs) — Replaced `_liveHistory` and global `_lastAnyReadingUtc` with `ChannelFreshnessTracker`, `LiveChannelChartBuilder`, and `BoundedUiUpdateCoalescer` wired onto `Dispatcher` + `_coalesceFlushTimer` (with epoch guard `_coalesceScheduleEpoch`). Separates multi-ECU responders (`7E8`, `7E9`, `(unknown ECU)`) into dedicated `ElmMonitorChannelItem` entries, clears `AcqChannelName`/`AcqReading`/`AcqAgeText`/`AcqQualityText`/`AcqPlot` on empty search or null selection without altering `OVL-D1` banners or `OVL-D3` lifecycle ownership, resets channels cleanly on `StartRecordingAsync`, flushes/clears safely on completion/`OnUnloaded`/`ShutdownAsync`/`Dispose`, and resyncs missed `RecentObservations` on `OnLoaded`.

### Tests (`tests/OpenVehicleLab.Desktop.Tests/Acquisition/`)
- [SensorFreshnessAndIdentityTests.cs](../../../tests/OpenVehicleLab.Desktop.Tests/Acquisition/SensorFreshnessAndIdentityTests.cs) — 15 Wave 2A unit/integration tests + 5 Wave 2B STA WPF `AcquisitionMonitor` integration tests (20 tests total).
- [SensorFreshnessPerformanceTests.cs](../../../tests/OpenVehicleLab.Desktop.Tests/Acquisition/SensorFreshnessPerformanceTests.cs) — Synthetic 20,000-observation burst benchmark comparing uncoalesced vs coalesced throughput, flush count, pending key bound, and managed allocations (`GC.GetAllocatedBytesForCurrentThread()`).

### Documentation (`docs/implementation/OVL-D2/`)
- `00_TASK_OVERVIEW.md` through `11_NEXT_TASK_PROPOSAL.md`.

---

## 2. Boundary Adherence

- `MainWindow.xaml*`, `DesktopSessionService.cs`, `Sessions/`, `Local*`, `OpenVehicleLab.Core/`, `.csproj`, `.slnx`, and `docs/audit/` were **not modified**.
- All `OVL-D1` (`AcquisitionTruthfulnessTracker`, `AcqFinalizationText`, `AcqPersistenceText`, `OpenSessionButton` eligibility) and `OVL-D3` (`AcquisitionLifecycleController`, `Unloaded`/`DetachUi`, `Loaded`/`AttachUi`, `ShutdownAsync`, `ActiveRecordingTask`, `"STALE:"` prefix on `AcqReading` post-stop) contracts remain intact and verified.
