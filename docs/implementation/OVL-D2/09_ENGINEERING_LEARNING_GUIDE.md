# OVL-D2 — Engineering Learning Guide

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Topic:** Per-Channel Identity, Monotonic Freshness Isolation, and Bounded UI Coalescing

---

## 1. Why Global Timestamps & Operation-Only Keys Mislead Operators

1. **Operation-Only Keys Merge Distinct ECUs:** In OBD-II / CAN diagnostics, multiple ECUs (e.g. `7E8` ECM and `7E9` TCM) can respond to the same `010C` request, and malformed/timeout replies often carry no ECU address (`null`). Keying live history only by `OperationId` interleaves traces from different ECUs into one deceptive polyline.
2. **Global Wall-Clock Age Masks Stalled Sensors:** Refreshing a single `_lastAnyReadingUtc` whenever *any* PID arrives makes a sensor that stopped updating 5 seconds ago appear `1.0 s` old simply because another sensor ticked. Furthermore, subtracting `DateTimeOffset.UtcNow` breaks whenever the host OS adjusts wall time.
3. **Coercing Missing/Invalid to `0` Destroys Diagnostic Truth:** A valid `0 km/h` vehicle speed reading is physically meaningful; an `Unsupported`, `Malformed`, `NoResponse`, or `Timeout` reply is *absent or invalid* evidence and must break chart runs rather than plotting `0`.

---

## 2. Patterns Applied in `OVL-D2`

1. **Session-Scoped Composite Identity (`MeasurementChannelKey`):** Including `AcquisitionContext`, `Service`, `ParameterId`, `OperationId`, `SignalId`, and normalized `ResponderEcu` (`"(unknown ECU)"` when null/blank) guarantees that sessions, ECUs, and anonymous replies never collide.
2. **Monotonic Host Age vs Source Ticks vs Wall UTC (`ChannelFreshnessTracker`):** Separating host monotonic elapsed time (`Stopwatch` ticks) from device `RelativeTimestampTicks` and informational `LastHostReceiptUtc` keeps age accurate across wall-clock jumps and lets backward device ticks flag clock discontinuities cleanly.
3. **Two-Lock Buffer-Swapping UI Coalescer (`BoundedUiUpdateCoalescer`):** Decoupling the UI preview rate from background SQLite recording via a bounded dictionary (`MaxPendingKeysCap`), reusable `_dispatchBuffer`, and at-most-one pending callback prevents dispatcher saturation while always delivering the latest sample per channel and never throttling durable storage.
