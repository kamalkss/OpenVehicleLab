# OVL-D2 — Performance & Allocation Report

- **Task ID:** `OVL-D2` (Wave 2A Foundation)
- **Benchmark Harness:** [SensorFreshnessPerformanceTests.cs](../../../tests/OpenVehicleLab.Desktop.Tests/Acquisition/SensorFreshnessPerformanceTests.cs)
- **Workload:** `20,000` synthetic `ElmAcquisitionObservation` updates across `6` distinct `MeasurementChannelKey` channels (`010C`, `0105`, `010D`, `0106`, `0110`, `0142` on `7E8`), representing a `200 ms` burst (`100,000 obs/s` simulated arrival rate) with a `50 ms` UI flush interval (`MinFlushInterval = 50 ms`).
- **Allocation Measurement API:** `GC.GetAllocatedBytesForCurrentThread()` after JIT warmup (`200` warmup iterations).

---

## 1. Observed Measured Results

Exact command executed in `Release` configuration:
```powershell
dotnet test <repo>\.wt\d2\tests\OpenVehicleLab.Desktop.Tests\OpenVehicleLab.Desktop.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~SensorFreshnessPerformanceTests --logger "console;verbosity=detailed"
```

| Mode | Elapsed Time | Throughput | UI Flushes / Chart Builds | Coalesced Updates | Peak Pending Keys | Managed Allocations | Bytes / Observation |
|---|---|---|---|---|---|---|---|
| **Uncoalesced** (tracker + `LiveChannelChartBuilder.Build` per observation) | `1916.97 ms` | `10,433 updates/s` | `20,000` | `0` | N/A | `583,713,584 B` | `29,185.7 B/obs` |
| **Coalesced** (`BoundedUiUpdateCoalescer`, `50 ms` interval + `LiveChannelChartBuilder.Build` per flush) | `5.85 ms` | `3,419,388 updates/s` | `5` (`charts=5`) | `19,975` | `6` (`<= 6`) | `37,072 B` | `1.9 B/obs` |

---

## 2. Key Performance Characteristics

1. **Dispatcher & Chart Redraw Reduction:** UI flushes and `SignalChartProjection` builds dropped from `20,000` to `5` (`4,000x` reduction over the `200 ms` burst window) while preserving the exact latest sample for every channel.
2. **Allocation Reduction:** Total managed heap allocations dropped from `583.7 MB` (`29,185.7 B/obs`) to `37.1 KB` (`1.9 B/obs`) due to dictionary in-place updates on existing keys and reuse of `_dispatchBuffer` across flushes.
3. **Strict Memory Bound:** `MaxPendingKeys` remained strictly bounded at `6` (equal to the active channel count and well below `DefaultMaxPendingKeys = 256`); adversarial distinct-key bursts are verified capped at `MaxPendingKeysCap` in `SensorFreshnessAndIdentityTests`.
4. **Zero Impact on Durable SQLite Path:** `BoundedUiUpdateCoalescer` operates exclusively on UI-preview notifications; `RecordingCoordinator` receives every raw observation on the background pipeline without coalescing or throttling.
