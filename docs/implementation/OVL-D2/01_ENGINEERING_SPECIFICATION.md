# OVL-D2 — Engineering Specification: Sensor Identity, Freshness & Coalescing

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Authoritative Contracts:** [EVIDENCE.md](../../contracts/EVIDENCE.md) · [CANONICAL.md](../../contracts/CANONICAL.md) · [SAFETY.md](../../SAFETY.md) · [06_DESKTOP_AND_USER_EXPERIENCE.md](../../audit/06_DESKTOP_AND_USER_EXPERIENCE.md) · [OVL-D1 Spec](../OVL-D1/01_ENGINEERING_SPECIFICATION.md)

---

## 1. Problem Statement (`F-D2`)

In the legacy `AcquisitionMonitor.xaml.cs` implementation:
1. Live observations were keyed solely by `OperationId` (`_liveHistory[obs.Operation.OperationId]`), merging responses from multiple ECUs (`7E8`, `7E9`, and unidentified responders) into one history list and one chart trace.
2. A single shared timestamp (`_lastAnyReadingUtc`) was overwritten by whichever observation arrived most recently and subtracted from wall-clock `DateTimeOffset.UtcNow`. Delivering RPM at `t=0` and Coolant Temp at `t=4` caused RPM's displayed age at `t=5` to read `~1 s` instead of `~5 s`, and left age calculations vulnerable to wall-clock jumps.
3. Filtering `SimChannelsList` to zero matches or clearing selection left previous reading/quality/chart details visible in `AcqChannelName`, `AcqReading`, `AcqAgeText`, `AcqQualityText`, and `AcqPlot`.
4. Live history and error state were not fully isolated across acquisition restarts or backward device-clock jumps (`RelativeTimestampTicks`), and every live observation immediately scheduled a `Dispatcher.BeginInvoke` + chart redraw without bounded coalescing.

---

## 2. Functional Requirements

- **FR-1 (Canonical Channel Identity — `MeasurementChannelKey`):**
  - Derive identity from `AcquisitionContext` (session discriminator), `ElmApprovedOperation` (`ExpectedService`, `ExpectedParameterId`, `OperationId`, resolved `SignalId`), and normalized `ResponderEcu`.
  - Normalize null/whitespace responder strings to `MeasurementChannelKey.UnknownResponder` (`"(unknown ECU)"`).
  - Keep `7E8`, `7E9`, `(unknown ECU)`, and different acquisition sessions strictly distinct.
- **FR-2 (Per-Channel Monotonic Freshness — `ChannelFreshnessSnapshot` & `ChannelFreshnessTracker`):**
  - Compute per-channel `Age` strictly from monotonic host ticks (`Stopwatch.GetTimestamp` / injected monotonic provider), never wall-clock UTC differences.
  - Keep `LastSourceTicks` (device/stream ticks) and `LastHostReceiptUtc` (informational wall-clock receipt) separate from monotonic `Age`.
  - Support an optional separate `GlobalStreamHeartbeatAge` without ever allowing an observation on channel X to refresh channel Y's `Age`.
  - Maintain bounded `RollingChartPointCap` (`120`) samples per `MeasurementChannelKey`.
- **FR-3 (Truthful Validity & Zero Preservation):**
  - Preserve legitimate numeric `0` (`SampleValidity.Valid` with `FixedPointValue(0, 0)`).
  - Never coerce `Missing`, `Invalid`, `UnsupportedOperation`, `Timeout`, `NoResponse`, or `MalformedResponse` to numeric `0`.
- **FR-4 (Clock Discontinuities & Live Charting — `LiveChannelChartBuilder`):**
  - Detect backward source ticks (`RelativeTimestampTicks < previousSourceTicks` or negative initial ticks), increment `ClockSegmentId`, set `HasClockDiscontinuity = true`, and count `DiscontinuityCount`.
  - Build `SignalChartProjection` strictly for one `MeasurementChannelKey`, splitting `SignalChartSegmentRun` across invalid/missing/unsupported points and clock discontinuities without interpolating across gaps.
- **FR-5 (Session Restart, Stop Staleness & Empty-Selection Clearing):**
  - `ResetForNewSession(string acquisitionContext)` clears all tracked channel histories, ages, discontinuities, global heartbeat, and selection, and rejects late observations carrying prior session contexts.
  - `MarkAcquisitionStopped()` marks sampled channels `IsStale = true` with explicit `"STALE:"` value prefix and `"STALE (... s)"` age text.
  - `ApplyVisibleFilter([])` and `SetSelectedChannel(null)` explicitly clear `SelectedChannelKey` and return `null` snapshot / empty chart projection so no stale detail remains.
- **FR-6 (Bounded UI Update Coalescing — `BoundedUiUpdateCoalescer`):**
  - Coalesce repeated UI updates per `MeasurementChannelKey` within `MinFlushInterval` while always retaining the latest observation per key.
  - Enforce `MaxPendingKeysCap` and expose `ObservationsIngested`, `UiFlushesExecuted`, `CoalescedCount`, `MaxPendingKeys`, `OverflowEvictedCount`, and `ScheduledCallbackCount`.
  - Never drop, throttle, or interfere with durable SQLite recording (`RecordingCoordinator`).
- **FR-7 (`OVL-D1` Compatibility):**
  - Compose cleanly with `AcquisitionTruthfulnessTracker` without modifying `OVL-D1` banners, finalization state, or navigation eligibility.
