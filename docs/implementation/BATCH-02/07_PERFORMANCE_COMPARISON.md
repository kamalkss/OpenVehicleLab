# Batch 02 — Performance Measurements and Comparison

All measurements below were recorded on **Windows 10.0.26300 (`X64`, 8 CPUs, `.NET 10.0.405` / Runtime `10.0.16`, Release configuration)** on integrated commit **`9ddb354`**. Zero numbers are extrapolated.

---

## 1. `OVL-S3` Locked Atomic JSON Sidecar Benchmarks (`LocalJsonStorageBenchmarkTests`)

Measured on `.NET` isolated temporary NTFS workspace (`MaxReadBytes = 4 MiB`, persistent `.lock` file):

| Operation / Payload | P50 (ms) | P95 (ms) | P99 (ms) | Mean (ms) | Mean Alloc (B) |
|---|---:|---:|---:|---:|---:|
| Uncontended Lock + Missing File Read | `0.767` | `1.266` | `1.266` | `0.748` | `1,124` |
| Locked Bounded Read (`N=10`, `6,933 B`) | `0.853` | `1.611` | `1.611` | `0.953` | `21,680` |
| Locked Bounded Read (`N=100`, `69,303 B`) | `1.044` | `1.625` | `1.625` | `1.161` | `188,116` |
| Locked Bounded Read (`N=500`, `346,503 B`) | `2.772` | `10.133` | `10.133` | `3.905` | `926,940` |
| Locked Atomic Upsert (`N=10`, `6,933 B`) | `16.696` | `22.485` | `22.485` | `17.300` | `47,784` |
| Locked Atomic Upsert (`N=100`, `69,303 B`) | `51.666` | `56.340` | `56.340` | `51.933` | `262,938` |
| Locked Atomic Upsert (`N=500`, `346,503 B`) | `226.148` | `408.540` | `408.540` | `256.496` | `1,700,730` |

**Contention Throughput:**
- `1` writer thread (`25` ops): total `599.01 ms`, **`41.7 ops/s`**, mean `23.960 ms/op`.
- `4` writer threads (`100` ops total): total `3,166.41 ms`, **`31.6 ops/s`**, mean `31.664 ms/op` (including flush-to-disk `Flush(true)` + atomic `File.Move` per transaction).

---

## 2. `OVL-D2` Burst UI Coalescing Benchmark (`SensorFreshnessPerformanceTests`)

Workload: **`20,000` synthetic observations across `6` channels during a `200 ms` simulated burst** (`50 ms` min flush interval):

| Metric | Uncoalesced Baseline (Loop Chart Rebuild per Obs) | Coalesced (`BoundedUiUpdateCoalescer`) | Observed Change |
|---|---:|---:|---|
| Elapsed Time | `1,593.04 ms` | `7.17 ms` | **`~222×` faster burst handling** |
| Effective Throughput | `12,555 updates/s` | `2,790,179 updates/s` | **`~222×` higher ingestion headroom** |
| Flush / Redraw Invocations | `20,000` | `5` (`charts=5`, `19,975` coalesced) | **`99.975%` reduction in UI redraw flushes** |
| Max Pending Keys Retained | Unbounded without coalescer | `6` (`<= 256` cap) | Bounded to active channels |
| Managed Allocations | `585,161,624 B` (`29,258.1 B/obs`) | `37,072 B` (`1.9 B/obs`) | **`99.994%` reduction in UI-path allocations** |

*Caveat noted by Wave 4 review (Agent 1):* The benchmark isolates the pure CPU/allocation path with `scheduleFlush: null` + synchronous `TryFlushDue()`, and checks `LiveChannelChartBuilder.Build` once per flush rather than full WPF `Dispatcher.BeginInvoke` + `SignalChartRenderer` Canvas layout passes.

---

## 3. `OVL-S1` SQLite Inspection Throughput (`InspectionThroughputBenchmarkTests` on `9ddb354`)

| Workload | Rows / Qual | PR #34 Ref P50 (ms) | `9ddb354` P50 (ms) | `9ddb354` P95 (ms) | `9ddb354` P99 (ms) | `9ddb354` Mean (ms) | Mean Alloc (B) |
|---|---|---:|---:|---:|---:|---:|---:|
| `bench-warmup` | 15 / 0 | — | `6.549` | `32.047` | `49.203` | `8.683` | `17,312` |
| `bench-warmup-5m` | 450 / 0 | — | `6.877` | `34.027` | `42.324` | `8.795` | `17,296` |
| `bench-5k-noq` | 5,000 / 0 | — | `9.635` | `13.131` | `54.826` | `11.408` | `17,155` |
| `bench-5k-qual` | 5,000 / 100 | — | `10.839` | `16.351` | `52.736` | `12.580` | `43,147` |
| `bench-25k-noq` | 25,000 / 0 | `29.681` | `31.772` | `59.652` | `75.117` | `34.709` | `17,144` |

**Interpretation:** Managed allocations stayed flat at `17,144 B` even on `25,000` rows (confirming covering-index streaming aggregation does not materialize BLOBs). P50 latency remains sensitive to Windows per-open unpooled SQLite file-open overhead (`~31.8 ms` here vs `29.681 ms` in PR #34 vs `52–79 ms` under concurrent host load).
