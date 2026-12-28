# OVL-D2 — Technical Design

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Target Assembly:** `OpenVehicleLab.Desktop` (namespace `OpenVehicleLab.Desktop.Acquisition`)

---

## 1. Architecture & Dataflow

```mermaid
flowchart LR
    Source["ElmObservationSource\n(background sequential poll)"] -->|All raw observations| Recorder["RecordingCoordinator -> SqliteSessionStore\n(durable path, never throttled)"]
    Source -->|Live preview callback| Coalescer["BoundedUiUpdateCoalescer\n(per-key latest sample, bounded pending keys)"]
    Coalescer -->|Bounded flush batch| Tracker["ChannelFreshnessTracker\n(per-MeasurementChannelKey ring buffer = 120)"]
    Tracker --> Snapshot["ChannelFreshnessSnapshot\n(monotonic Age, ClockSegmentId, Validity)"]
    Tracker --> ChartBuilder["LiveChannelChartBuilder\n(single-key SignalChartProjection)"]
    ChartBuilder --> Renderer["SignalChartRenderer\n(WPF Canvas, split runs + gap/invalid markers)"]
```

---

## 2. Key Design Decisions & Alternatives

| Component | Design Choice | Alternative Considered | Rationale |
|---|---|---|---|
| `MeasurementChannelKey` | Composite value-equality record: `(AcquisitionContext, Service, ParameterId, OperationId, SignalId, ResponderEcu)` with `OrdinalIgnoreCase` on `ResponderEcu` and `UnknownResponder = "(unknown ECU)"`. | String concatenation key (`$"{opId}@{ecu}"`). | Explicit typed fields prevent delimiter injection/collisions, normalize null/blank responders consistently, and reuse `ObdPidDecoder.SignalIdForPid` so `Ok` and `NoResponse` observations for the same operation/ECU share the same key. |
| `ChannelFreshnessTracker` | `Stopwatch` / injected monotonic tick provider (`_getMonotonicTicks`), `O(1)` 120-slot circular buffer per key, explicit `lock (_gate)`, and `GlobalStreamHeartbeatAge` computed separately. | `DateTimeOffset.UtcNow` subtraction and `List.RemoveAt(0)`. | Immune to NTP/DST/user wall-clock jumps, avoids O(N) array shifts, and preserves per-channel age isolation while still exposing an optional stream heartbeat. |
| `LiveChannelChartBuilder` | Single-key `SignalChartProjection` builder splitting runs on `Invalid`/`Missing`/`Unsupported` and `ClockSegmentId` discontinuities with monotonic non-overlapping X coordinates across segment splits. | Plotting raw `RelativeTimestampTicks` across a backward jump. | Raw backward ticks overlap earlier points and draw backwards lines on `SignalChartRenderer`; shifting post-discontinuity segments forward with an explicit `GapMarker` and `TimeAxisUnit` note renders cleanly left-to-right without interpolating across discontinuities. |
| `BoundedUiUpdateCoalescer` | Two-lock design (`_flushDispatchGate` outside `_gate`), reusable `_dispatchBuffer` list, FIFO eviction at `MaxPendingKeysCap`, and `Action<Action, TimeSpan>?` scheduling seam. | Allocating a new snapshot list per flush or calling `Dispatcher.BeginInvoke` per sample. | Avoids deadlocks if `onFlush` inspects/enqueues, achieves ~1.9 B/obs steady-state managed allocation during bursts, bounds dispatcher work to at most 1 pending callback, and enables 100% deterministic unit tests without sleeps. |
