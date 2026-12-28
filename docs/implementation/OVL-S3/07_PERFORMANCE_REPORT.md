# OVL-S3 — Performance Report

- **Task ID:** `OVL-S3`
- **Benchmark Harness:** [`tests/OpenVehicleLab.Core.Tests/Diagnostics/LocalJsonStorageBenchmarkTests.cs`](../../../tests/OpenVehicleLab.Core.Tests/Diagnostics/LocalJsonStorageBenchmarkTests.cs) (`[Explicit]`, 3 warm-up + 15 measured iterations per workload in Release configuration)
- **Command:** `dotnet test <repo>\.wt\s3\tests\OpenVehicleLab.Core.Tests\OpenVehicleLab.Core.Tests.csproj -c Release --no-build --disable-build-servers -m:1 --filter FullyQualifiedName~LocalJsonStorageBenchmarkTests --logger "console;verbosity=detailed"`

---

## 1. Measured Latency, Scaling & Managed Allocations

| Workload | File Size (B) | P50 (ms) | P95 (ms) | P99 (ms) | Mean (ms) | Mean Alloc (B) |
|---|---:|---:|---:|---:|---:|---:|
| Uncontended Lock + Missing Read | 0 | 0.808 | 3.035 | 3.035 | 1.105 | 1,124 |
| `LoadAll` (`N = 10` entries) | 6,933 | 1.174 | 2.737 | 2.737 | 1.350 | 21,680 |
| `LoadAll` (`N = 100` entries) | 69,303 | 1.170 | 1.788 | 1.788 | 1.233 | 188,116 |
| `LoadAll` (`N = 500` entries, max cap) | 346,503 | 3.080 | 8.191 | 8.191 | 3.483 | 924,249 |
| `Upsert` (`N = 10` entries) | 6,933 | 18.413 | 27.901 | 27.901 | 19.268 | 47,784 |
| `Upsert` (`N = 100` entries) | 69,303 | 50.642 | 55.228 | 55.228 | 51.146 | 262,923 |
| `Upsert` (`N = 500` entries, max cap) | 346,503 | 220.757 | 392.808 | 392.808 | 254.786 | 1,289,199 |

## 2. Contention Throughput (`LocalVehicleHistoryStore.Upsert`, 5 ms `LockPollInterval`)

| Concurrency | Total Ops | Total Elapsed (ms) | Throughput (ops/s) | Mean Latency (ms/op) |
|---|---:|---:|---:|---:|
| 1 thread (uncontended) | 25 | 750.73 | 33.3 | 30.029 |
| 4 threads (barrier-synchronized) | 100 | 3,635.42 | 27.5 | 36.354 |

---

## 3. Engineering Analysis

1. **Zero-Copy Bounded Read Buffer:** Using `ArrayPool<byte>.Shared` + `MemoryStream.TryGetBuffer` passes the buffered UTF-8 span directly into `JsonSerializer.Deserialize<T>` after trimming any UTF-8 BOM, keeping missing-file lock+read overhead at `1,124 B` and `0.808 ms` P50, and full `MaxEntries = 500` (`346.5 KB`) reads at `3.080 ms` P50.
2. **Durability Cost on Writes:** Write latency is dominated by `Flush(flushToDisk: true)` (`FlushFileBuffers`) and `File.Move(tempPath, TargetPath, overwrite: true)` metadata durability barriers on Windows NTFS (`18.4 ms` at 7 KB up to `220.8 ms` at 346.5 KB). Since sidecar stores hold at most 200–500 user actions, this durability cost is well within interactive desktop tolerances.
3. **4-Thread Contention Overhead:** Under 4-way simultaneous contention with `LockPollInterval = 5 ms`, mean per-op latency increased by only `6.3 ms/op` (`36.354 ms` vs. `30.029 ms`), confirming clean lock handoff without busy-spin thrashing.
