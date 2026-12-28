# OVL-D2 — Failure Mode Analysis (Wave 2A Foundation)

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Scope:** Channel identity, freshness isolation, clock discontinuities, stale selection clearing, and UI burst coalescing

---

## 1. Failure Modes Remediated

| ID | Failure Mode | Legacy Behavior (`F-D2`) | Remediated Behavior (Wave 2A) |
|---|---|---|---|
| **FM-1** | **Cross-channel age contamination** | `_lastAnyReadingUtc` was overwritten by any observation on any PID, making an unsampled/stalled channel appear fresh (`1 s` instead of `5 s`). | `ChannelFreshnessTracker` stores `LastHostMonotonicTicks` per `MeasurementChannelKey`; `GlobalStreamHeartbeatAge` is exposed separately and never modifies per-channel `Age`. |
| **FM-2** | **Wall-clock jump corrupts age** | `DateTimeOffset.UtcNow - _lastAnyReadingUtc` could go negative or jump by hours on NTP/DST/clock adjustments. | Per-channel `Age` is computed solely from monotonic `Stopwatch` ticks (`_getMonotonicTicks`), clamped `>= TimeSpan.Zero`; `LastHostReceiptUtc` is informational only. |
| **FM-3** | **Multi-ECU & anonymous responder collision** | `_liveHistory[obs.Operation.OperationId]` merged `7E8`, `7E9`, and `null` ECU replies into one list and one chart. | `MeasurementChannelKey` includes normalized `ResponderEcu` (`"(unknown ECU)"` when null/whitespace), isolating `7E8`, `7E9`, and anonymous traces completely. |
| **FM-4** | **Invalid / unsupported / missing coerced to `0`** | Downstream formatting or plotting could confuse unavailable sensors with numeric zero. | `ChannelFreshnessSnapshot` and `LiveChannelChartBuilder` distinguish `Valid` zero (`0 km/h`) from `Invalid`, `Missing`, `Timeout`, and `UnsupportedOperation` (`LatestValue == null`). |
| **FM-5** | **Stale detail left after empty search or restart** | Empty filter left previous channel's reading/chart visible; restart did not isolate late callbacks or reset all per-channel states cleanly. | `ApplyVisibleFilter([])` / `SetSelectedChannel(null)` clears `SelectedChannelKey`, snapshot, and chart; `ResetForNewSession` clears all state and rejects prior `AcquisitionContext` keys. |
| **FM-6** | **Backward device-clock tick corrupts live chart** | Raw `RelativeTimestampTicks` could draw lines backwards across a clock reset. | `ChannelFreshnessTracker` increments `ClockSegmentId` and flags `HasClockDiscontinuity`; `LiveChannelChartBuilder` splits `SignalChartSegmentRun`s and adds an explicit `GapMarker` with monotonic X coordinates. |
| **FM-7** | **Burst observations flood WPF dispatcher** | Every observation immediately posted `Dispatcher.BeginInvoke` + chart rebuild. | `BoundedUiUpdateCoalescer` coalesces repeated keys within `MinFlushInterval`, retains latest samples, caps pending keys (`MaxPendingKeysCap`), and leaves SQLite recording unthrottled. |

---

## 2. Residual Scope (Wave 2B)

- Wiring `ChannelFreshnessTracker`, `LiveChannelChartBuilder`, and `BoundedUiUpdateCoalescer` into `AcquisitionMonitor.xaml` and `AcquisitionMonitor.xaml.cs` happens in Wave 2B immediately after `OVL-D3` UI lifecycle changes merge.
